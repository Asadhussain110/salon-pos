export interface ActivationErrorLogs {
  count(message: string, sinceUtc: string): Promise<number>;
  insert(row: { level: "warning"; message: string }): Promise<void>;
}

export function activationFailureMessage(ipHash: string): string {
  if (!/^[a-f0-9]{64}$/.test(ipHash)) throw new Error("Invalid activation IP hash");
  return `activation_failed ip_sha256=${ipHash}`;
}

export async function hashActivationIp(ipAddress: string): Promise<string> {
  if (!ipAddress.trim()) throw new Error("Activation IP is required");
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(ipAddress.trim()));
  return Array.from(new Uint8Array(digest), (byte) => byte.toString(16).padStart(2, "0")).join("");
}

export async function assertActivationAllowed(logs: ActivationErrorLogs, ipHash: string, now = new Date()): Promise<void> {
  const since = new Date(now.getTime() - 3600000).toISOString();
  const failures = await logs.count(activationFailureMessage(ipHash), since);
  if (!Number.isInteger(failures) || failures < 0) throw new Error("Activation rate-limit count failed");
  if (failures >= 10) throw new Error("Activation rate limit exceeded");
}

export async function recordActivationFailure(logs: ActivationErrorLogs, ipAddress: string): Promise<void> {
  await logs.insert({ level: "warning", message: activationFailureMessage(await hashActivationIp(ipAddress)) });
}
