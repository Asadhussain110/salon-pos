import { assertActivationAllowed, ActivationRateLimitError, type ActivationErrorLogs, hashActivationIp, recordActivationFailure } from "../shared/activation_rate_limit.ts";
import { errorResponse, jsonResponse } from "../shared/http.ts";
import { type LicensePayload } from "../shared/license_token.ts";

export type ActivationConfig = {
  salonUrl: string; anonKey: string; displayName: string; logoUrl: string | null; plan: string;
  features: Record<string, boolean>; paidUntil: string; readOnlyAfter: string; lockAfter: string; suspended: boolean;
};
export interface ActivationDatabase {
  prepare(input: { code: string; fingerprint: string }): Promise<{ salonId: string; deviceId: string | null }>;
  redeem(input: { code: string; deviceId: string; deviceName: string; fingerprint: string; platform: string }): Promise<{ salonId: string; deviceId: string }>;
  config(salonId: string): Promise<ActivationConfig>;
}
export class ActivationError extends Error {
  constructor(readonly kind: "invalid_code" | "device_limit") { super(kind); }
}
type ActivationRequest = { code: string; device_name: string; machine_fingerprint_hash: string; platform: string };
export type ActivationDeps = {
  db: ActivationDatabase; logs: ActivationErrorLogs; clock: () => Date; kid: string;
  sign: (payload: LicensePayload) => Promise<string>;
};
function input(value: unknown): ActivationRequest {
  if (!value || typeof value !== "object" || Array.isArray(value)) throw new ActivationError("invalid_code");
  const row = value as Record<string, unknown>;
  if (typeof row.code !== "string" || !row.code.trim() || row.code.length > 64 ||
    typeof row.device_name !== "string" || !row.device_name.trim() || row.device_name.length > 100 || /[<>&\p{Cc}]/u.test(row.device_name) ||
    typeof row.machine_fingerprint_hash !== "string" || !/^[a-f0-9]{64}$/i.test(row.machine_fingerprint_hash) ||
    typeof row.platform !== "string" || !["windows", "android", "ios", "web"].includes(row.platform)) throw new ActivationError("invalid_code");
  return { code: row.code, device_name: row.device_name.trim(), machine_fingerprint_hash: row.machine_fingerprint_hash.toLowerCase(), platform: row.platform };
}
async function failed(deps: ActivationDeps, ip: string, kind: ActivationError["kind"] = "invalid_code") {
  try {
    if (!await recordActivationFailure(deps.logs, ip, deps.clock())) return errorResponse("rate_limited", 429);
  } catch {
    await deps.logs.insert({ level: "error", message: "activation_rate_limit_error count=1" }).catch(() => undefined);
    return errorResponse("internal_error", 500);
  }
  return kind === "device_limit"
    ? jsonResponse({ error: kind, message: "Device limit reached for this plan" }, 403)
    : jsonResponse({ error: kind }, 400);
}
export async function activate(request: Request, deps: ActivationDeps): Promise<Response> {
  const ip = request.headers.get("x-forwarded-for")?.split(",").at(-1)?.trim() || "unknown";
  try { await assertActivationAllowed(deps.logs, await hashActivationIp(ip), deps.clock()); }
  catch (error) {
    if (error instanceof ActivationRateLimitError) return errorResponse("rate_limited", 429);
    await deps.logs.insert({ level: "error", message: "activation_rate_limit_error count=1" }).catch(() => undefined);
    return errorResponse("internal_error", 500);
  }
  let body: ActivationRequest;
  try {
    if (request.method !== "POST") throw new ActivationError("invalid_code");
    body = input(await request.json());
  } catch { return await failed(deps, ip); }
  let prepared: { salonId: string; deviceId: string | null };
  try {
    prepared = await deps.db.prepare({ code: body.code, fingerprint: body.machine_fingerprint_hash });
  } catch (error) {
    if (error instanceof ActivationError) return await failed(deps, ip, error.kind);
    return errorResponse("internal_error", 500);
  }
  let c: ActivationConfig;
  try { c = await deps.db.config(prepared.salonId); }
  catch { return errorResponse("internal_error", 500); }
  const issueToken = async (deviceId: string) => {
    const issued = deps.clock();
    if (!Number.isFinite(issued.getTime()) || !c.salonUrl || !c.anonKey) throw new Error("Invalid activation configuration");
    return await deps.sign({
      salon: prepared.salonId, device: deviceId, plan: c.plan, features: c.features, display_name: c.displayName,
      paid_until: c.paidUntil, read_only_after: c.readOnlyAfter, lock_after: c.lockAfter, suspended: c.suspended,
      issued_at: issued.toISOString(), valid_until: new Date(issued.getTime() + 14 * 86400000).toISOString(), kid: deps.kid,
    });
  };
  const proposedDeviceId = prepared.deviceId ?? crypto.randomUUID();
  let token: string;
  try { token = await issueToken(proposedDeviceId); }
  catch { return errorResponse("internal_error", 500); }
  let redeemed: { salonId: string; deviceId: string };
  try {
    redeemed = await deps.db.redeem({ code: body.code, deviceId: proposedDeviceId, deviceName: body.device_name, fingerprint: body.machine_fingerprint_hash, platform: body.platform });
  } catch (error) {
    if (error instanceof ActivationError) return await failed(deps, ip, error.kind);
    return errorResponse("internal_error", 500);
  }
  try {
    if (redeemed.deviceId !== proposedDeviceId) token = await issueToken(redeemed.deviceId);
    return jsonResponse({ salon_id: prepared.salonId, salon_url: c.salonUrl, anon_key: c.anonKey, branding: { display_name: c.displayName, logo_url: c.logoUrl }, features: c.features, token, device_id: redeemed.deviceId });
  } catch { return errorResponse("internal_error", 500); }
}

export class PostgRestActivationDb implements ActivationDatabase, ActivationErrorLogs {
  constructor(private readonly baseUrl: string, private readonly serviceRoleKey: string, private readonly fetcher: typeof fetch = fetch) {}
  private call(path: string, init: RequestInit = {}) {
    return this.fetcher(`${this.baseUrl.replace(/\/$/, "")}${path}`, { ...init, headers: {
      ...init.headers, authorization: `Bearer ${this.serviceRoleKey}`, apikey: this.serviceRoleKey, "content-type": "application/json",
    } });
  }
  async prepare(value: { code: string; fingerprint: string }) {
    const response = await this.call("/rpc/prepare_activation_code", { method: "POST", body: JSON.stringify({
      p_code: value.code, p_machine_fingerprint: value.fingerprint,
    }) });
    if (!response.ok) {
      const body = await response.json().catch(() => null) as { message?: string } | null;
      if (body?.message === "invalid or expired code") throw new ActivationError("invalid_code");
      throw new Error("Activation preparation failed");
    }
    const rows = await response.json() as { r_salon_id: string; r_device_id: string | null }[];
    if (rows.length !== 1) throw new Error("Activation preparation failed");
    return { salonId: rows[0].r_salon_id, deviceId: rows[0].r_device_id };
  }
  async redeem(value: { code: string; deviceId: string; deviceName: string; fingerprint: string; platform: string }) {
    const response = await this.call("/rpc/redeem_activation_code_v2", { method: "POST", body: JSON.stringify({
      p_code: value.code, p_device_id: value.deviceId, p_device_name: value.deviceName, p_machine_fingerprint: value.fingerprint, p_platform: value.platform,
    }) });
    if (!response.ok) {
      const body = await response.json().catch(() => null) as { message?: string } | null;
      if (body?.message === "device limit reached") throw new ActivationError("device_limit");
      if (body?.message === "invalid or expired code") throw new ActivationError("invalid_code");
      throw new Error("Activation redemption failed");
    }
    const rows = await response.json() as { r_salon_id: string; r_device_id: string }[];
    if (rows.length !== 1) throw new Error("Activation redemption failed");
    return { salonId: rows[0].r_salon_id, deviceId: rows[0].r_device_id };
  }
  private async one(path: string): Promise<Record<string, any>> {
    const response = await this.call(path), rows = response.ok ? await response.json() as Record<string, any>[] : [];
    if (!response.ok || rows.length !== 1) throw new Error("Activation configuration failed");
    return rows[0];
  }
  async config(salonId: string): Promise<ActivationConfig> {
    const id = encodeURIComponent(salonId);
    const [s, l, p] = await Promise.all([
      this.one(`/salons?id=eq.${id}&select=supabase_url,supabase_anon_key,display_name,logo_url`),
      this.one(`/v_license_state?salon_id=eq.${id}&select=paid_until,read_only_after,lock_after,suspended,features`),
      this.one(`/licenses?salon_id=eq.${id}&select=plan:plans(code)`),
    ]);
    return { salonUrl: s.supabase_url, anonKey: s.supabase_anon_key, displayName: s.display_name, logoUrl: s.logo_url,
      plan: p.plan.code, features: l.features, paidUntil: new Date(l.paid_until).toISOString(),
      readOnlyAfter: new Date(l.read_only_after).toISOString(), lockAfter: new Date(l.lock_after).toISOString(), suspended: l.suspended };
  }
  async count(message: string, sinceUtc: string): Promise<number> {
    const response = await this.call(`/error_logs?message=eq.${encodeURIComponent(message)}&created_at=gte.${encodeURIComponent(sinceUtc)}&select=id`, { method: "HEAD", headers: { Prefer: "count=exact" } });
    const match = response.headers.get("content-range")?.match(/\/(\d+)$/);
    if (!response.ok || !match) throw new Error("Activation rate-limit count failed");
    return Number(match[1]);
  }
  async insert(row: { level: "warning" | "error"; message: string }): Promise<void> {
    const response = await this.call("/error_logs", { method: "POST", headers: { Prefer: "return=minimal" }, body: JSON.stringify(row) });
    if (!response.ok) throw new Error("Activation failure logging failed");
  }
  async reserve(message: string, sinceUtc: string): Promise<boolean> {
    const response = await this.call("/rpc/reserve_activation_failure", { method: "POST", body: JSON.stringify({ p_message: message, p_since: sinceUtc, p_limit: 10 }) });
    if (!response.ok) throw new Error("Activation rate-limit reservation failed");
    const allowed = await response.json();
    if (typeof allowed !== "boolean") throw new Error("Activation rate-limit reservation failed");
    return allowed;
  }
}
