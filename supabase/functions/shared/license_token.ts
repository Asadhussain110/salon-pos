export type LicensePayload = {
  salon: string;
  device: string;
  plan: string;
  features: Record<string, boolean>;
  display_name: string;
  paid_until: string;
  read_only_after: string;
  lock_after: string;
  suspended: boolean;
  issued_at: string;
  valid_until: string;
  kid: string;
};

const encoder = new TextEncoder();
const decoder = new TextDecoder();
const utc = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,6})?Z$/;
const encode = (data: Uint8Array) => btoa(String.fromCharCode(...data))
  .replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
function decode(value: string): Uint8Array<ArrayBuffer> {
  if (!value || !/^[A-Za-z0-9_-]+$/.test(value)) throw new Error("Invalid license token");
  const padded = value.replaceAll("-", "+").replaceAll("_", "/") + "=".repeat((4 - value.length % 4) % 4);
  const binary = atob(padded);
  const result = new Uint8Array(binary.length);
  for (let index = 0; index < binary.length; index++) result[index] = binary.charCodeAt(index);
  if (encode(result) !== value) throw new Error("Invalid license token");
  return result;
}
function timestamp(value: string): number {
  if (!utc.test(value)) throw new Error("Invalid license timestamp");
  const parsed = Date.parse(value);
  if (!Number.isFinite(parsed) || new Date(parsed).toISOString().slice(0, 19) !== value.slice(0, 19)) {
    throw new Error("Invalid license timestamp");
  }
  return parsed;
}
function validate(payload: LicensePayload) {
  const strings = [payload.salon, payload.device, payload.plan, payload.display_name, payload.kid];
  if (strings.some((value) => typeof value !== "string" || !value.trim()) ||
    typeof payload.suspended !== "boolean" || !payload.features || Array.isArray(payload.features) ||
    Object.values(payload.features).some((value) => typeof value !== "boolean")) {
    throw new Error("Invalid license payload");
  }
  const paid = timestamp(payload.paid_until);
  const readonly = timestamp(payload.read_only_after);
  const lock = timestamp(payload.lock_after);
  const issued = timestamp(payload.issued_at);
  const valid = timestamp(payload.valid_until);
  if (paid > readonly || readonly > lock || valid !== issued + 14 * 86400000) {
    throw new Error("Invalid license chronology");
  }
}

export async function signLicenseToken(payload: LicensePayload, privateKey: CryptoKey): Promise<string> {
  validate(payload);
  if (privateKey.algorithm.name !== "Ed25519" || privateKey.type !== "private") throw new Error("Invalid signing key");
  const body = encoder.encode(JSON.stringify(payload));
  const signature = new Uint8Array(await crypto.subtle.sign("Ed25519", privateKey, body));
  return `${encode(body)}.${encode(signature)}`;
}

export async function verifyLicenseToken(
  token: string,
  publicKeysByKid: Readonly<Record<string, Uint8Array>>,
  now = new Date(),
  allowedExpiryDays = 0,
): Promise<LicensePayload> {
  try {
    const parts = token.split(".");
    if (parts.length !== 2 || !Number.isInteger(allowedExpiryDays) || allowedExpiryDays < 0 || allowedExpiryDays > 60) {
      throw new Error("Invalid license token");
    }
    const body = decode(parts[0]);
    const signature = decode(parts[1]);
    if (signature.length !== 64) throw new Error("Invalid license token");
    const payload = JSON.parse(decoder.decode(body)) as LicensePayload;
    const rawKey = publicKeysByKid[payload.kid];
    if (!rawKey || rawKey.length !== 32) throw new Error("Unknown license key");
    const key = await crypto.subtle.importKey("raw", new Uint8Array(rawKey), "Ed25519", false, ["verify"]);
    if (!await crypto.subtle.verify("Ed25519", key, signature, body)) throw new Error("Invalid license signature");
    validate(payload);
    const expires = timestamp(payload.valid_until) + allowedExpiryDays * 86400000;
    if (!Number.isFinite(now.getTime()) || now.getTime() > expires) throw new Error("Expired license token");
    return payload;
  } catch {
    throw new Error("License token verification failed");
  }
}
