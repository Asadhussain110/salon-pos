import {
  signLicenseToken,
  verifyLicenseToken,
  type LicensePayload,
} from "./license_token.ts";
import { decryptSalonSecret, encryptSalonSecret } from "./salon_secrets.ts";
import {
  activationFailureMessage,
  assertActivationAllowed,
  type ActivationErrorLogs,
  hashActivationIp,
  recordActivationFailure,
} from "./activation_rate_limit.ts";
import { errorResponse, jsonResponse } from "./http.ts";

function assert(value: unknown, message = "assertion failed"): asserts value {
  if (!value) throw new Error(message);
}
async function rejects(fn: () => Promise<unknown>) {
  let rejected = false;
  try { await fn(); } catch { rejected = true; }
  assert(rejected, "operation must fail closed");
}
const bytes = (value: string) => new TextEncoder().encode(value);
const base64url = (value: Uint8Array | ArrayBuffer) => {
  const data = value instanceof Uint8Array ? value : new Uint8Array(value);
  return btoa(String.fromCharCode(...data)).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
};
const payload: LicensePayload = {
  salon: "11111111-1111-1111-1111-111111111111",
  device: "22222222-2222-2222-2222-222222222222",
  plan: "pro",
  features: { barcode: true, inventory: false },
  display_name: "Test Salon",
  paid_until: "2027-01-01T00:00:00Z",
  read_only_after: "2027-01-08T00:00:00Z",
  lock_after: "2027-01-15T00:00:00Z",
  suspended: false,
  issued_at: "2026-11-25T00:00:00Z",
  valid_until: "2026-12-09T00:00:00Z",
  kid: "test-key",
};
async function fixture() {
  const pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const raw = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey));
  return { pair, keys: { "test-key": raw } };
}

Deno.test("LIC-02 Deno Ed25519 round trip preserves the signed UTC payload", async () => {
  const { pair, keys } = await fixture();
  const token = await signLicenseToken(payload, pair.privateKey);
  const verified = await verifyLicenseToken(token, keys, new Date(payload.issued_at));
  assert(JSON.stringify(verified) === JSON.stringify(payload));
  assert(token.split(".").length === 2);
});

Deno.test("LIC-02 tamper wrong kid expired and wrong algorithm fail closed", async () => {
  const { pair, keys } = await fixture();
  const token = await signLicenseToken(payload, pair.privateKey);
  const [body, signature] = token.split(".");
  const changed = { ...payload, plan: "forged" };
  const forgedBody = base64url(bytes(JSON.stringify(changed)));
  await rejects(() => verifyLicenseToken(`${forgedBody}.${signature}`, keys, new Date(payload.issued_at)));
  const wrongKid = await signLicenseToken({ ...payload, kid: "unknown" }, pair.privateKey);
  await rejects(() => verifyLicenseToken(wrongKid, keys, new Date(payload.issued_at)));
  await rejects(() => verifyLicenseToken(token, keys, new Date("2026-12-09T00:00:00.001Z")));
  const hmac = await crypto.subtle.importKey("raw", bytes("test-only-hmac"), { name: "HMAC", hash: "SHA-512" }, false, ["sign"]);
  const wrongAlgorithm = base64url(await crypto.subtle.sign("HMAC", hmac, bytes(body)));
  await rejects(() => verifyLicenseToken(`${body}.${wrongAlgorithm}`, keys, new Date(payload.issued_at)));
  await rejects(() => signLicenseToken({ ...payload, paid_until: "2026-01-01T00:00:00.1234567Z" }, pair.privateKey));
});

Deno.test("SEC-01 ADM-16 salon secret AES-GCM rejects tamper and wrong key without plaintext leakage", async () => {
  const key = base64url(crypto.getRandomValues(new Uint8Array(32)));
  const otherKey = base64url(crypto.getRandomValues(new Uint8Array(32)));
  const plaintext = "test-only salon credential";
  const salonA = "11111111-1111-1111-1111-111111111111", salonB = "22222222-2222-2222-2222-222222222222";
  const encryptBound = encryptSalonSecret as unknown as (value: string, encodedKey: string, salonId: string) => Promise<string>;
  const decryptBound = decryptSalonSecret as unknown as (envelope: string, encodedKey: string, salonId: string) => Promise<string>;
  const encrypted = await encryptBound(plaintext, key, salonA);
  assert(!encrypted.includes(plaintext));
  assert(await decryptBound(encrypted, key, salonA) === plaintext);
  await rejects(() => decryptBound(encrypted, otherKey, salonA));
  await rejects(() => decryptBound(encrypted, key, salonB), );
  const parts = encrypted.split(".");
  const tampered = new Uint8Array(atob(parts[2].replaceAll("-", "+").replaceAll("_", "/")).split("").map((c) => c.charCodeAt(0)));
  tampered[0] ^= 1;
  await rejects(() => decryptBound(`${parts[0]}.${parts[1]}.${base64url(tampered)}`, key, salonA));
  const response = errorResponse("internal_error", 500);
  const body = await response.text();
  assert(!body.includes(plaintext) && body === '{"error":"internal_error"}');
  assert(response.headers.get("cache-control") === "no-store");
  assert((await jsonResponse({ ok: true })).status === 200);
});

Deno.test("SEC-09 activation failures are IP-hashed and the eleventh hourly attempt is blocked", async () => {
  const rows: { level: "warning" | "error"; message: string }[] = [];
  let countedSince = "";
  const logs: ActivationErrorLogs = {
    count: (message, since) => {
      countedSince = since;
      return Promise.resolve(rows.filter((row) => row.message === message).length);
    },
    insert: (row) => { rows.push(row); return Promise.resolve(); },
  };
  const ip = "203.0.113.10";
  const ipHash = await hashActivationIp(ip);
  assert(/^[a-f0-9]{64}$/.test(ipHash) && !activationFailureMessage(ipHash).includes(ip));
  assert(await hashActivationIp("1.2.3.4") === await hashActivationIp("::ffff:1.2.3.4"), "R4S-4 mapped IPv4 has a separate bucket");
  assert(await hashActivationIp("1.2.3.4") === await hashActivationIp("::ffff:102:304"), "R4S-4 hex-mapped IPv4 has a separate bucket");
  assert(await hashActivationIp("2001:0db8:0:0:0:0:0:1") === await hashActivationIp("2001:db8::1"), "R4S-4 equivalent IPv6 has a separate bucket");
  await recordActivationFailure(logs, ip);
  assert(rows.length === 1 && rows[0].level === "warning" && !rows[0].message.includes(ip));
  const now = new Date("2026-11-25T12:00:00Z");
  for (let count = 1; count < 9; count++) await recordActivationFailure(logs, ip);
  await assertActivationAllowed(logs, ipHash, now);
  await recordActivationFailure(logs, ip);
  await assertActivationAllowed(logs, await hashActivationIp("198.51.100.2"), now);
  await rejects(() => assertActivationAllowed(logs, ipHash, now));
  assert(countedSince === "2026-11-25T11:00:00.000Z");
  assert(Number(rows.length) === 10);
});
