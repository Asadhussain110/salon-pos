import { errorResponse, jsonResponse } from "../shared/http.ts";
import { verifyLicenseToken } from "../shared/license_token.ts";

export type SalonConnection = { url: string; restUrl: string; anonKey: string; encryptedServiceRoleKey: string };
export type StaffCaller = { id: string; role: string; isActive: boolean; authUserId: string | null };
export type StaffTarget = StaffCaller & { cnic: string | null };
export type StaffLoginAudit = { salonId: string | null; deviceId: string | null; actorStaffId: string | null; outcome: "attempt" | "allowed" | "refused" };
export class AuthEmailConflict extends Error {}
export interface StaffLoginCentral {
  connection(salonId: string, deviceId: string): Promise<SalonConnection | null>;
  audit(row: StaffLoginAudit): Promise<void>;
}
export interface StaffLoginAdmin {
  caller(salonJwt: string): Promise<StaffCaller | null>;
  target(staffId: string): Promise<StaffTarget | null>;
  createAuthUser(email: string, password: string): Promise<string>;
  link(staffId: string, authUserId: string): Promise<boolean>;
  deleteAuthUser(authUserId: string): Promise<void>;
}
export type CreateStaffLoginDeps = {
  central: StaffLoginCentral;
  admin: (connection: SalonConnection, serviceRoleKey: string) => StaffLoginAdmin;
  decrypt: (envelope: string, key: string, salonId: string) => Promise<string>;
  auditFallback?: (message: string) => void;
  secretsKey: string;
  publicKeysByKid: Readonly<Record<string, Uint8Array>>;
  clock: () => Date;
  password: () => string;
};
type Input = { token: string; salonJwt: string; salonId: string; staffId: string; email: string; role: "manager" | "helper"; cnic: string };
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const email = /^[A-Za-z0-9][A-Za-z0-9._%+-]{0,63}@[A-Za-z0-9](?:[A-Za-z0-9.-]{0,251})\.[A-Za-z]{2,63}$/;
const fields = ["token", "salon_jwt", "salon_id", "staff_id", "email", "role", "cnic"];
export function normalizeStaffCnic(value: string): string {
  if (!/^([0-9]{5})-?([0-9]{7})-?([0-9])$/.test(value)) throw new Error("Invalid CNIC");
  return value.replaceAll("-", "");
}
export function temporaryPassword(): string {
  return btoa(String.fromCharCode(...crypto.getRandomValues(new Uint8Array(24)))).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
}
function input(value: unknown): Input {
  if (!value || typeof value !== "object" || Array.isArray(value)) throw new Error("Invalid request");
  const row = value as Record<string, unknown>;
  if (Object.keys(row).length !== fields.length || !fields.every((key) => Object.hasOwn(row, key)) ||
    typeof row.token !== "string" || !row.token || row.token.length > 16384 ||
    typeof row.salon_jwt !== "string" || !row.salon_jwt || row.salon_jwt.length > 16384 ||
    typeof row.salon_id !== "string" || !uuid.test(row.salon_id) || typeof row.staff_id !== "string" || !uuid.test(row.staff_id) ||
    typeof row.email !== "string" || row.email.length > 254 || !email.test(row.email) ||
    (row.role !== "manager" && row.role !== "helper") || typeof row.cnic !== "string" || row.cnic.length > 15) throw new Error("Invalid request");
  return { token: row.token, salonJwt: row.salon_jwt, salonId: row.salon_id, staffId: row.staff_id,
    email: row.email.toLowerCase(), role: row.role, cnic: normalizeStaffCnic(row.cnic) };
}
export async function createStaffLogin(request: Request, deps: CreateStaffLoginDeps): Promise<Response> {
  let salonId: string | null = null, deviceId: string | null = null, actorStaffId: string | null = null;
  const record = async (outcome: StaffLoginAudit["outcome"]) => {
    try { await deps.central.audit({ salonId, deviceId, actorStaffId, outcome }); return true; } catch { return false; }
  };
  const finish = async (response: Response, outcome: "allowed" | "refused" = "refused") =>
    await record(outcome) ? response : errorResponse("internal_error", 500);
  let body: Input;
  try { if (request.method !== "POST") throw new Error("Invalid request"); body = input(await request.json()); }
  catch { return await finish(errorResponse("invalid_request", 400)); }
  try {
    const token = await verifyLicenseToken(body.token, deps.publicKeysByKid, deps.clock()).catch(() => null);
    if (!token) return await finish(errorResponse("unauthorized", 401));
    if (token.suspended || Date.parse(token.read_only_after) <= deps.clock().getTime()) return await finish(errorResponse("forbidden", 403));
    salonId = token.salon; deviceId = token.device;
    if (salonId !== body.salonId) return await finish(errorResponse("forbidden", 403));
    const connection = await deps.central.connection(salonId, deviceId);
    if (!connection) return await finish(errorResponse("unauthorized", 401));
    const serviceRoleKey = await deps.decrypt(connection.encryptedServiceRoleKey, deps.secretsKey, salonId);
    const admin = deps.admin(connection, serviceRoleKey);
    const caller = await admin.caller(body.salonJwt);
    if (!caller || !caller.isActive || !caller.authUserId) return await finish(errorResponse("unauthorized", 401));
    actorStaffId = caller.id;
    if (!["owner", "manager"].includes(caller.role)) return await finish(errorResponse("forbidden", 403));
    const target = await admin.target(body.staffId);
    if (!target || !target.isActive || target.role === "owner" || target.role !== body.role || target.cnic !== body.cnic ||
      (caller.role !== "owner" && target.role !== "helper")) return await finish(errorResponse("forbidden", 403));
    if (target.authUserId) return await finish(errorResponse("conflict", 409));
    if (!await record("attempt")) return errorResponse("internal_error", 500);
    const clearPassword = deps.password();
    if (clearPassword.length < 12 || clearPassword.length > 128) return await finish(errorResponse("internal_error", 500));
    let authUserId: string;
    try { authUserId = await admin.createAuthUser(body.email, clearPassword); }
    catch (error) { return await finish(errorResponse(error instanceof AuthEmailConflict ? "conflict" : "internal_error", error instanceof AuthEmailConflict ? 409 : 500)); }
    try {
      if (!await admin.link(target.id, authUserId)) {
        await admin.deleteAuthUser(authUserId);
        return await finish(errorResponse("conflict", 409));
      }
    } catch {
      try { await admin.deleteAuthUser(authUserId); } catch { return await finish(errorResponse("internal_error", 500)); }
      return await finish(errorResponse("internal_error", 500));
    }
    const success = jsonResponse({ staff_id: target.id, auth_user_id: authUserId, email: body.email, temporary_password: clearPassword });
    if (!await record("allowed")) (deps.auditFallback ?? console.error)("create_staff_login_audit_failure count=1");
    return success;
  } catch { return await finish(errorResponse("internal_error", 500)); }
}

export class PostgRestStaffLoginCentral implements StaffLoginCentral {
  constructor(private readonly baseUrl: string, private readonly serviceRoleKey: string, private readonly fetcher: typeof fetch = fetch, private readonly salonRestPath = "/rest/v1") {}
  private call(path: string, init: RequestInit = {}) {
    return this.fetcher(`${this.baseUrl.replace(/\/$/, "")}${path}`, { ...init, headers: { ...init.headers,
      authorization: `Bearer ${this.serviceRoleKey}`, apikey: this.serviceRoleKey, "content-type": "application/json" } });
  }
  private async one(path: string): Promise<Record<string, any>> {
    const response = await this.call(path), rows = response.ok ? await response.json() : [];
    if (!response.ok || !Array.isArray(rows) || rows.length !== 1) throw new Error("Staff-login central lookup failed");
    return rows[0];
  }
  async connection(salonId: string, deviceId: string): Promise<SalonConnection | null> {
    const salon = encodeURIComponent(salonId), device = encodeURIComponent(deviceId);
    const response = await this.call(`/devices?id=eq.${device}&salon_id=eq.${salon}&select=is_revoked`);
    const devices = response.ok ? await response.json() : [];
    if (!response.ok || !Array.isArray(devices) || devices.length > 1) throw new Error("Staff-login device lookup failed");
    if (devices.length === 0 || devices[0].is_revoked) return null;
    const [s, secret] = await Promise.all([
      this.one(`/salons?id=eq.${salon}&select=supabase_url,supabase_anon_key,status`),
      this.one(`/salon_secrets?salon_id=eq.${salon}&select=service_role_key_encrypted`),
    ]);
    if (s.status !== "active" || !s.supabase_url || !s.supabase_anon_key || !secret.service_role_key_encrypted) return null;
    const url = s.supabase_url.replace(/\/$/, "");
    return { url, restUrl: url + this.salonRestPath, anonKey: s.supabase_anon_key, encryptedServiceRoleKey: secret.service_role_key_encrypted };
  }
  async audit(row: StaffLoginAudit): Promise<void> {
    const response = await this.call("/error_logs", { method: "POST", headers: { Prefer: "return=minimal" }, body: JSON.stringify({
      salon_id: row.salonId, device_id: row.deviceId, level: "info",
      message: `create_staff_login outcome=${row.outcome} count=1 actor_staff_id=${row.actorStaffId ?? "unverified"}`,
    }) });
    if (!response.ok) throw new Error("Staff-login audit failed");
  }
}

export class PostgRestStaffLoginAdmin implements StaffLoginAdmin {
  constructor(private readonly connection: SalonConnection, private readonly serviceRoleKey: string, private readonly fetcher: typeof fetch = fetch) {}
  private call(path: string, init: RequestInit = {}, callerJwt?: string) {
    const credential = callerJwt ?? this.serviceRoleKey;
    return this.fetcher(`${this.connection.restUrl}${path}`, { ...init, headers: { ...init.headers,
      authorization: `Bearer ${credential}`, apikey: callerJwt ? this.connection.anonKey : this.serviceRoleKey, "content-type": "application/json" } });
  }
  private async one(path: string): Promise<Record<string, any> | null> {
    const response = await this.call(path), rows = response.ok ? await response.json() : [];
    if (!response.ok || !Array.isArray(rows) || rows.length > 1) throw new Error("Salon staff lookup failed");
    return rows[0] ?? null;
  }
  async caller(salonJwt: string): Promise<StaffCaller | null> {
    const response = await this.call("/rpc/my_staff_id", { method: "POST", body: "{}", headers: { Prefer: "return=minimal" } }, salonJwt);
    if ([401, 403].includes(response.status)) return null;
    const id = response.ok ? await response.json() : null;
    if (!response.ok) throw new Error("Salon caller verification failed");
    if (typeof id !== "string" || !uuid.test(id)) return null;
    const row = await this.one(`/staff?id=eq.${encodeURIComponent(id)}&select=id,role,is_active,auth_user_id`);
    return row ? { id: row.id, role: row.role, isActive: row.is_active, authUserId: row.auth_user_id } : null;
  }
  async target(staffId: string): Promise<StaffTarget | null> {
    const row = await this.one(`/staff?id=eq.${encodeURIComponent(staffId)}&select=id,role,is_active,auth_user_id,staff_private(cnic)`);
    if (!row) return null;
    const privateRows = Array.isArray(row.staff_private) ? row.staff_private : [row.staff_private];
    return { id: row.id, role: row.role, isActive: row.is_active, authUserId: row.auth_user_id, cnic: privateRows[0]?.cnic ?? null };
  }
  async createAuthUser(email: string, password: string): Promise<string> {
    const response = await this.fetcher(`${this.connection.url}/auth/v1/admin/users`, { method: "POST", headers: {
      authorization: `Bearer ${this.serviceRoleKey}`, apikey: this.serviceRoleKey, "content-type": "application/json",
    }, body: JSON.stringify({ email, password, email_confirm: true }) });
    const body = await response.json().catch(() => null) as Record<string, any> | null;
    if (!response.ok) {
      const detail = JSON.stringify(body).toLowerCase();
      if ([400, 409, 422].includes(response.status) && /user_already_exists|already registered|duplicate.*email|email.*(?:already|exists|duplicate)/.test(detail)) throw new AuthEmailConflict();
      throw new Error("Auth user creation failed");
    }
    const id = body?.id ?? body?.user?.id;
    if (typeof id !== "string" || !uuid.test(id)) throw new Error("Auth user creation failed");
    return id;
  }
  async link(staffId: string, authUserId: string): Promise<boolean> {
    const response = await this.call(`/staff?id=eq.${encodeURIComponent(staffId)}&auth_user_id=is.null`, { method: "PATCH",
      headers: { Prefer: "return=representation" }, body: JSON.stringify({ auth_user_id: authUserId }) });
    const rows = response.ok ? await response.json() : [];
    if (!response.ok || !Array.isArray(rows)) throw new Error("Staff login link failed");
    if (rows.length === 0) return false;
    if (rows.length !== 1 || rows[0].auth_user_id !== authUserId) throw new Error("Staff login link failed");
    return true;
  }
  async deleteAuthUser(authUserId: string): Promise<void> {
    const response = await this.fetcher(`${this.connection.url}/auth/v1/admin/users/${encodeURIComponent(authUserId)}`, { method: "DELETE",
      headers: { authorization: `Bearer ${this.serviceRoleKey}`, apikey: this.serviceRoleKey } });
    if (!response.ok) throw new Error("Auth user cleanup failed");
  }
}
