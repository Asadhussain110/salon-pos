export interface ActivationErrorLogs {
  count(message: string, sinceUtc: string): Promise<number>;
  insert(row: { level: "warning" | "error"; message: string }): Promise<void>;
  reserve?(message: string, sinceUtc: string): Promise<boolean>;
}

export class ActivationRateLimitError extends Error {}

export function activationFailureMessage(ipHash: string): string {
  if (!/^[a-f0-9]{64}$/.test(ipHash)) throw new Error("Invalid activation IP hash");
  return `activation_failed ip_sha256=${ipHash}`;
}

function ipv4(value: string): string | null {
  const parts = value.split(".");
  if (parts.length !== 4 || parts.some((part) => !/^\d{1,3}$/.test(part) || Number(part) > 255)) return null;
  return parts.map(Number).join(".");
}

export function normalizeActivationIp(ipAddress: string): string {
  const original = ipAddress.trim().toLowerCase();
  const direct = ipv4(original);
  if (direct) return direct;
  const value = original.startsWith("[") && original.endsWith("]") ? original.slice(1, -1) : original;
  const mappedDotted = value.match(/^::ffff:(.+)$/);
  if (mappedDotted) {
    const mapped = ipv4(mappedDotted[1]);
    if (mapped) return mapped;
  }
  let canonical: string;
  try { canonical = new URL(`http://[${value}]/`).hostname.slice(1, -1); }
  catch { return "invalid"; }
  const mappedHex = canonical.match(/^::ffff:([0-9a-f]{1,4}):([0-9a-f]{1,4})$/);
  if (mappedHex) {
    const high = parseInt(mappedHex[1], 16), low = parseInt(mappedHex[2], 16);
    return `${high >> 8}.${high & 255}.${low >> 8}.${low & 255}`;
  }
  return canonical;
}

export async function hashActivationIp(ipAddress: string): Promise<string> {
  if (!ipAddress.trim()) throw new Error("Activation IP is required");
  const normalized = normalizeActivationIp(ipAddress);
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(normalized));
  return Array.from(new Uint8Array(digest), (byte) => byte.toString(16).padStart(2, "0")).join("");
}

export async function assertActivationAllowed(logs: ActivationErrorLogs, ipHash: string, now = new Date()): Promise<void> {
  const since = new Date(now.getTime() - 3600000).toISOString();
  const failures = await logs.count(activationFailureMessage(ipHash), since);
  if (!Number.isInteger(failures) || failures < 0) throw new Error("Activation rate-limit count failed");
  if (failures >= 10) throw new ActivationRateLimitError("Activation rate limit exceeded");
}

export async function recordActivationFailure(logs: ActivationErrorLogs, ipAddress: string, now = new Date()): Promise<boolean> {
  const message = activationFailureMessage(await hashActivationIp(ipAddress));
  if (logs.reserve) return await logs.reserve(message, new Date(now.getTime() - 3600000).toISOString());
  await logs.insert({ level: "warning", message });
  return true;
}
