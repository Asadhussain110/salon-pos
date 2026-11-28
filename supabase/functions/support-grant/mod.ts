import { errorResponse, jsonResponse } from "../shared/http.ts";
import { verifyLicenseToken } from "../shared/license_token.ts";
import type { SalonConnection, StaffLoginAdmin, StaffLoginCentral } from "../create-staff-login/mod.ts";

export type GrantStatus = { active: boolean; expiresAt: string | null };
export interface SupportGrantStore {
  status(salonId: string, now: string): Promise<GrantStatus>;
  create(salonId: string, grantedAt: string, expiresAt: string): Promise<void>;
  revoke(salonId: string, now: string): Promise<boolean>;
  log(salonId: string, action: "grant_create_attempt" | "grant_revoke" | "grant_status", actorStaffId: string): Promise<void>;
}
export type SupportGrantDeps = {
  central: StaffLoginCentral; grants: SupportGrantStore; secretsKey: string;
  admin: (connection: SalonConnection, serviceRoleKey: string) => StaffLoginAdmin;
  decrypt: (envelope: string, key: string, salonId: string) => Promise<string>;
  publicKeysByKid: Readonly<Record<string, Uint8Array>>; clock: () => Date;
};
type Input = { token: string; salonJwt: string; salonId: string; action: "create" | "revoke" | "status" };
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
function input(value: unknown): Input {
  if (!value || typeof value !== "object" || Array.isArray(value)) throw new Error("Invalid request");
  const row = value as Record<string, unknown>, fields = ["token", "salon_jwt", "salon_id", "action"];
  if (Object.keys(row).length !== fields.length || !fields.every((key) => Object.hasOwn(row, key)) ||
    typeof row.token !== "string" || !row.token || row.token.length > 16384 ||
    typeof row.salon_jwt !== "string" || !row.salon_jwt || row.salon_jwt.length > 16384 ||
    typeof row.salon_id !== "string" || !uuid.test(row.salon_id) || !["create", "revoke", "status"].includes(row.action as string)) throw new Error("Invalid request");
  return { token: row.token, salonJwt: row.salon_jwt, salonId: row.salon_id, action: row.action as Input["action"] };
}
const response = (status: GrantStatus) => jsonResponse({ active: status.active, expires_at: status.expiresAt });
export async function supportGrant(request: Request, deps: SupportGrantDeps): Promise<Response> {
  let body: Input;
  try { if (request.method !== "POST") throw new Error("Invalid request"); body = input(await request.json()); }
  catch { return errorResponse("invalid_request", 400); }
  try {
    const token = await verifyLicenseToken(body.token, deps.publicKeysByKid, deps.clock()).catch(() => null);
    if (!token) return errorResponse("unauthorized", 401);
    const now = deps.clock();
    if (token.suspended || Date.parse(token.read_only_after) <= now.getTime()) return errorResponse("forbidden", 403);
    if (token.salon !== body.salonId) return errorResponse("forbidden", 403);
    const connection = await deps.central.connection(token.salon, token.device);
    if (!connection) return errorResponse("unauthorized", 401);
    const key = await deps.decrypt(connection.encryptedServiceRoleKey, deps.secretsKey, token.salon);
    const caller = await deps.admin(connection, key).caller(body.salonJwt);
    if (!caller || !caller.isActive || !caller.authUserId) return errorResponse("unauthorized", 401);
    if (caller.role !== "owner") return errorResponse("forbidden", 403);
    const at = now.toISOString(), current = body.action === "status" ? null : await deps.grants.status(token.salon, at);
    if (body.action === "create" && current?.active) return errorResponse("conflict", 409);
    if (body.action === "revoke" && !current?.active) return errorResponse("conflict", 409);
    await deps.grants.log(token.salon, body.action === "create" ? "grant_create_attempt" : body.action === "revoke" ? "grant_revoke" : "grant_status", caller.id);
    if (body.action === "create") {
      const expiresAt = new Date(now.getTime() + 86400000).toISOString();
      try { await deps.grants.create(token.salon, at, expiresAt); }
      catch (error) { if (error instanceof SupportGrantConflict) return errorResponse("conflict", 409); throw error; }
      return response({ active: true, expiresAt });
    }
    if (body.action === "revoke") {
      if (!await deps.grants.revoke(token.salon, at)) return errorResponse("conflict", 409);
      return response({ active: false, expiresAt: null });
    }
    return response(await deps.grants.status(token.salon, at));
  } catch { return errorResponse("internal_error", 500); }
}

export class SupportGrantConflict extends Error {}
export class PostgRestSupportGrantStore implements SupportGrantStore {
  constructor(private readonly baseUrl: string, private readonly serviceRoleKey: string, private readonly fetcher: typeof fetch = fetch) {}
  private call(path: string, init: RequestInit = {}) {
    return this.fetcher(`${this.baseUrl.replace(/\/$/, "")}${path}`, { ...init, headers: { ...init.headers,
      authorization: `Bearer ${this.serviceRoleKey}`, apikey: this.serviceRoleKey, "content-type": "application/json" } });
  }
  async status(salonId: string, now: string): Promise<GrantStatus> {
    const activeResponse = await this.call("/rpc/has_support_grant", { method: "POST", body: JSON.stringify({ p_salon: salonId }) });
    const active = activeResponse.ok ? await activeResponse.json() : null;
    if (!activeResponse.ok || typeof active !== "boolean") throw new Error("Support-grant status failed");
    if (!active) return { active: false, expiresAt: null };
    const result = await this.call(`/support_grants?salon_id=eq.${encodeURIComponent(salonId)}&revoked_at=is.null&expires_at=gt.${encodeURIComponent(now)}&select=expires_at&order=expires_at.desc&limit=1`);
    const rows = result.ok ? await result.json() : null;
    if (!result.ok || !Array.isArray(rows)) throw new Error("Support-grant read failed");
    if (rows.length === 0) return { active: false, expiresAt: null };
    if (typeof rows[0].expires_at !== "string" || !Number.isFinite(Date.parse(rows[0].expires_at))) throw new Error("Support-grant row invalid");
    return { active: true, expiresAt: new Date(rows[0].expires_at).toISOString() };
  }
  async create(salonId: string, grantedAt: string, expiresAt: string): Promise<void> {
    const result = await this.call("/rpc/create_support_grant_singleton", { method: "POST",
      body: JSON.stringify({ p_salon: salonId, p_granted_at: grantedAt, p_expires_at: expiresAt }) });
    const created = result.ok ? await result.json() : null;
    if (result.ok && created === false) throw new SupportGrantConflict();
    if (!result.ok || created !== true) throw new Error("Support-grant create failed");
  }
  async revoke(salonId: string, now: string): Promise<boolean> {
    const result = await this.call(`/support_grants?salon_id=eq.${encodeURIComponent(salonId)}&revoked_at=is.null&expires_at=gt.${encodeURIComponent(now)}`, {
      method: "PATCH", headers: { Prefer: "return=representation" }, body: JSON.stringify({ revoked_at: now }) });
    const rows = result.ok ? await result.json() : null;
    if (!result.ok || !Array.isArray(rows)) throw new Error("Support-grant revoke failed");
    return rows.length > 0;
  }
  async log(salonId: string, action: "grant_create_attempt" | "grant_revoke" | "grant_status", actorStaffId: string): Promise<void> {
    const result = await this.call("/support_access_log", { method: "POST", headers: { Prefer: "return=minimal" },
      body: JSON.stringify({ salon_id: salonId, action, detail: `count=1 actor_staff_id=${actorStaffId}` }) });
    if (!result.ok) throw new Error("Support-grant audit failed");
  }
}
