import { activate, ActivationError, PostgRestActivationDb, type ActivationConfig, type ActivationDatabase } from "./mod.ts";
import { type ActivationErrorLogs, hashActivationIp } from "../shared/activation_rate_limit.ts";
import { type LicensePayload, signLicenseToken, verifyLicenseToken } from "../shared/license_token.ts";

function assert(value: unknown, message = "assertion failed"): asserts value { if (!value) throw new Error(message); }
const now = () => new Date("2026-11-25T00:00:00Z");
const config: ActivationConfig = {
  salonUrl: "http://127.0.0.1:3001", anonKey: "test-public-anon", displayName: "Test Salon", logoUrl: null,
  plan: "pro", features: { barcode: true }, paidUntil: "2027-01-01T00:00:00Z",
  readOnlyAfter: "2027-01-08T00:00:00Z", lockAfter: "2027-01-15T00:00:00Z", suspended: false,
};
const request = (code = "ABCDE-12345", ip = "203.0.113.10", fingerprint = "f".repeat(64)) => new Request("http://localhost/activate", {
  method: "POST", headers: { "content-type": "application/json", "x-forwarded-for": ip },
  body: JSON.stringify({ code, device_name: "Front PC", machine_fingerprint_hash: fingerprint, platform: "windows" }),
});
function fixture(kind: ActivationError["kind"] = "invalid_code", alwaysFail = false) {
  const rows: { level: "warning"; message: string }[] = [];
  const logs: ActivationErrorLogs = {
    count: (message) => Promise.resolve(rows.filter((row) => row.message === message).length),
    insert: (row) => { rows.push(row); return Promise.resolve(); },
  };
  let redemptions = 0;
  const db: ActivationDatabase = {
    redeem: () => { redemptions++; return alwaysFail || kind === "device_limit" || redemptions > 1
      ? Promise.reject(new ActivationError(kind))
      : Promise.resolve({ salonId: "11111111-1111-1111-1111-111111111111", deviceId: "22222222-2222-2222-2222-222222222222" }); },
    config: () => Promise.resolve(config),
  };
  return { rows, logs, db, redemptions: () => redemptions };
}
async function signer() {
  const pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey));
  return { publicKey, sign: (payload: LicensePayload) => signLicenseToken(payload, pair.privateKey) };
}

Deno.test("LIC-01 LIC-02 activate returns config and a handler-signed token without secrets", async () => {
  const f = fixture(), sign = await signer();
  const response = await activate(request(), { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign });
  assert(response.status === 200 && response.headers.get("cache-control") === "no-store");
  const body = await response.json();
  assert(body.salon_url === config.salonUrl && body.anon_key === config.anonKey && body.device_id);
  assert(body.branding.display_name === "Test Salon" && body.features.barcode === true);
  const payload = await verifyLicenseToken(body.token, { "test-key": sign.publicKey }, now());
  assert(payload.device === body.device_id && payload.plan === "pro" && payload.valid_until === "2026-12-09T00:00:00.000Z");
  const serialized = JSON.stringify(body);
  assert(!serialized.includes("service_role") && !serialized.includes("db_password") && !serialized.includes("f".repeat(64)));
});

Deno.test("LIC-01 LIC-10 failures are generic except device limit and never log activation inputs", async () => {
  const f = fixture(), sign = await signer();
  await activate(request(), { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign });
  const shapes: string[] = [];
  for (const code of ["USED-12345", "EXPIRED-12345", "REVOKED-12345", "UNKNOWN-12345"]) {
    const response = await activate(request(code), { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign });
    shapes.push(await response.text());
    assert(response.status === 400);
  }
  assert(shapes.every((shape) => shape === '{"error":"invalid_code"}'));
  const limited = fixture("device_limit");
  const response = await activate(request(), { db: limited.db, logs: limited.logs, clock: now, kid: "test-key", sign: sign.sign });
  assert(response.status === 403 && (await response.text()).includes("Device limit reached for this plan"));
  const logs = JSON.stringify([...f.rows, ...limited.rows]);
  assert(!logs.includes("203.0.113.10") && !logs.includes("12345") && !logs.includes("f".repeat(64)));
});

Deno.test("SEC-09 eleventh failed activation is 429 before the code table is touched", async () => {
  const f = fixture("invalid_code", true), sign = await signer();
  const deps = { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign };
  let last = new Response();
  for (let attempt = 1; attempt <= 10; attempt++) { last = await activate(request(`BAD-${attempt}`), deps); assert(last.status === 400); }
  const calls = f.redemptions();
  const blocked = await activate(request("ELEVENTH"), deps);
  assert(blocked.status === 429 && await blocked.text() === '{"error":"rate_limited"}');
  assert(f.rows.length === 10 && f.redemptions() === calls);
});

Deno.test("SEC-01 activation transport and configuration failures return fixed safe errors", async () => {
  const f = fixture("invalid_code", true), sign = await signer();
  const deps = { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign };
  const put = await activate(new Request(request(), { method: "PUT" }), deps);
  assert(put.status === 400 && f.redemptions() === 0);
  f.logs.insert = () => Promise.reject(new Error("test-only logging detail"));
  const logging = await activate(request(), deps);
  assert(logging.status === 500 && await logging.text() === '{"error":"internal_error"}');
  const missing = fixture();
  missing.db.config = () => Promise.resolve({ ...config, anonKey: "" });
  const response = await activate(request(), { ...deps, db: missing.db, logs: missing.logs });
  assert(response.status === 500 && await response.text() === '{"error":"internal_error"}');
});

const b64 = (data: Uint8Array | string) => btoa(typeof data === "string" ? data : String.fromCharCode(...data))
  .replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
async function serviceJwt() {
  const header = b64(JSON.stringify({ alg: "HS256", typ: "JWT" }));
  const payload = b64(JSON.stringify({ role: "service_role", exp: Math.floor(Date.now() / 1000) + 3600 }));
  const key = await crypto.subtle.importKey("raw", new TextEncoder().encode("test-jwt-secret-change-in-production"), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const signature = new Uint8Array(await crypto.subtle.sign("HMAC", key, new TextEncoder().encode(`${header}.${payload}`)));
  return `${header}.${payload}.${b64(signature)}`;
}
async function psql(sql: string) {
  const result = await new Deno.Command("C:\\Program Files\\PostgreSQL\\18\\bin\\psql.exe", {
    args: ["-U", "postgres", "-h", "127.0.0.1", "-p", "5432", "-w", "-d", "central", "-v", "ON_ERROR_STOP=1", "-At", "-c", sql],
    stdout: "piped", stderr: "piped",
  }).output();
  assert(result.success, new TextDecoder().decode(result.stderr));
  return new TextDecoder().decode(result.stdout).trim();
}

Deno.test("LIC-01 LIC-02 SEC-09 real PostgREST redeems once verifies token and limits failures", async () => {
  const salon = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa", ip = "203.0.113.77";
  const failureMessage = `activation_failed ip_sha256=${await hashActivationIp(ip)}`;
  const cleanup = `delete from public.error_logs where message='${failureMessage}'; delete from public.salons where id='${salon}';`;
  await psql(cleanup);
  try {
    await psql(`insert into public.salons(id,code,name,display_name,supabase_url,supabase_anon_key,status) values('${salon}','activate-test','Activate Test','Handler Salon','http://127.0.0.1:3001','test-public-anon','active'); insert into public.licenses(salon_id,plan_id,paid_until,features) select '${salon}',id,'2027-01-01T00:00:00Z','{"inventory":true}' from public.plans where code='basic'; insert into public.activation_codes(salon_id,code_hash,expires_at) values('${salon}',encode(extensions.digest('ABCDE-12345','sha256'),'hex'),now()+interval '72 hours'),('${salon}',encode(extensions.digest('EXPIRE-12345','sha256'),'hex'),now()-interval '1 hour'); insert into public.error_logs(level,message,created_at) values('warning','${failureMessage}',now()-interval '2 hours');`);
    const jwt = await serviceJwt(), db = new PostgRestActivationDb("http://127.0.0.1:3000", jwt), sign = await signer();
    assert(await db.count(failureMessage, new Date(Date.now() - 3600000).toISOString()) === 0);
    const deps = { db, logs: db, clock: () => new Date(), kid: "test-key", sign: sign.sign };
    const response = await activate(request("ABCDE-12345", ip, "F".repeat(64)), deps);
    assert(response.status === 200);
    const body = await response.json(), device = body.device_id as string;
    const payload = await verifyLicenseToken(body.token, { "test-key": sign.publicKey }, new Date());
    assert(payload.salon === salon && payload.device === device && body.branding.display_name === "Handler Salon");
    const rows = await (await fetch(`http://127.0.0.1:3000/devices?id=eq.${device}&select=id,salon_id,name,machine_fingerprint`, { headers: { authorization: `Bearer ${jwt}`, apikey: jwt } })).json();
    assert(rows.length === 1 && rows[0].salon_id === salon && rows[0].machine_fingerprint === "f".repeat(64));
    await psql(`update public.licenses set max_devices=1 where salon_id='${salon}'; insert into public.activation_codes(salon_id,code_hash,expires_at) values('${salon}',encode(extensions.digest('LIMIT-12345','sha256'),'hex'),now()+interval '72 hours');`);
    const limited = await activate(request("LIMIT-12345", ip, "e".repeat(64)), deps);
    assert(limited.status === 403 && (await limited.text()).includes("Device limit reached for this plan"));
    assert((await psql(`select used_at is null from public.activation_codes where salon_id='${salon}' and code_hash=encode(extensions.digest('LIMIT-12345','sha256'),'hex');`)) === "t");
    await psql(`update public.devices set is_revoked=true,revoked_at=now() where id='${device}';`);
    assert((await activate(request("ABCDE-12345", ip), deps)).status === 400);
    assert((await psql(`select is_revoked from public.devices where id='${device}';`)) === "t");
    assert((await activate(request("EXPIRE-12345", ip), deps)).status === 400);
    for (let attempt = 4; attempt <= 10; attempt++) assert((await activate(request(`UNKNOWN-${attempt}`, ip), deps)).status === 400);
    assert((await activate(request("UNKNOWN-11", ip), deps)).status === 429);
    assert((await psql(`select count(*) from public.error_logs where message='${failureMessage}' and created_at>=now()-interval '1 hour';`)) === "10");
  } finally { await psql(cleanup); }
});
