import { errorResponse, jsonResponse } from "../shared/http.ts";
import { type LicensePayload, verifyLicenseToken } from "../shared/license_token.ts";

export type HeartbeatContext = {
  salonCode: string; displayName: string; logoUrl: string | null; releaseChannel: "stable" | "beta"; salonStatus: string;
  plan: string; features: Record<string, boolean>; paidUntil: string; readOnlyAfter: string; lockAfter: string;
  viewSuspended: boolean; state: string; deviceRevoked: boolean;
};
export type HealthReport = {
  salonId: string; deviceId: string; appVersion: string; pendingSyncCount: number; clockDriftSeconds: number;
  errorCount24h: number; dbSizeMb: number; lastBackupAt: string | null; lastBackupStatus: "success" | "failed" | null; serverTime: string;
};
export interface HeartbeatDatabase {
  context(salonId: string, deviceId: string): Promise<HeartbeatContext | null>;
  record(report: HealthReport): Promise<void>;
  announcements(salonId: string, serverTime: string): Promise<Record<string, unknown>[]>;
  releases(platform: string, channel: string): Promise<Record<string, unknown>[]>;
  supportGranted(salonId: string): Promise<boolean>;
}
export type HeartbeatDeps = {
  db: HeartbeatDatabase; clock: () => Date; publicKeysByKid: Readonly<Record<string, Uint8Array>>; kid: string;
  sign: (payload: LicensePayload) => Promise<string>;
};
type HeartbeatInput = Omit<HealthReport, "salonId" | "deviceId" | "clockDriftSeconds" | "serverTime"> & { token: string; platform: string; localClock: string };
const utc = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,6})?Z$/;
function timestamp(value: unknown): string | null {
  if (typeof value !== "string" || !utc.test(value)) return null;
  const parsed = Date.parse(value);
  return Number.isFinite(parsed) && new Date(parsed).toISOString().slice(0, 19) === value.slice(0, 19) ? new Date(parsed).toISOString() : null;
}
const count = (value: unknown) => Number.isInteger(value) && (value as number) >= 0 && (value as number) <= 1_000_000_000;
function input(value: unknown): HeartbeatInput {
  if (!value || typeof value !== "object" || Array.isArray(value)) throw new Error("Invalid request");
  const row = value as Record<string, unknown>, localClock = timestamp(row.local_clock), backup = row.last_backup_at === null ? null : timestamp(row.last_backup_at);
  if (typeof row.token !== "string" || !row.token || row.token.length > 16384 ||
    typeof row.app_version !== "string" || !/^[0-9A-Za-z][0-9A-Za-z._-]{0,31}$/.test(row.app_version) ||
    typeof row.platform !== "string" || !["windows", "android", "ios", "web"].includes(row.platform) ||
    !count(row.pending_sync_count) || !count(row.error_count_24h) || !localClock ||
    typeof row.local_db_size_mb !== "number" || !Number.isFinite(row.local_db_size_mb) || row.local_db_size_mb < 0 || row.local_db_size_mb > 1_000_000_000 ||
    (row.last_backup_at !== null && !backup) || !["success", "failed", null].includes(row.last_backup_status as string | null) ||
    (backup === null) !== (row.last_backup_status === null)) throw new Error("Invalid request");
  return { token: row.token, appVersion: row.app_version, platform: row.platform, pendingSyncCount: row.pending_sync_count as number,
    localClock, errorCount24h: row.error_count_24h as number, dbSizeMb: row.local_db_size_mb,
    lastBackupAt: backup, lastBackupStatus: row.last_backup_status as "success" | "failed" | null };
}
const invalidToken = () => errorResponse("invalid_token", 401);
async function rolloutBucket(salonCode: string): Promise<number> {
  const hash = new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(salonCode)));
  return new DataView(hash.buffer).getUint32(0) % 100;
}
export async function heartbeat(request: Request, deps: HeartbeatDeps): Promise<Response> {
  let body: HeartbeatInput;
  try {
    if (request.method !== "POST") throw new Error("Invalid request");
    body = input(await request.json());
  } catch { return errorResponse("invalid_request", 400); }
  let payload: LicensePayload;
  try { payload = await verifyLicenseToken(body.token, deps.publicKeysByKid, deps.clock(), 60); }
  catch { return invalidToken(); }
  try {
    const c = await deps.db.context(payload.salon, payload.device);
    if (!c || c.deviceRevoked) return invalidToken();
    const server = deps.clock(), serverTime = server.toISOString();
    const drift = Math.round((server.getTime() - Date.parse(body.localClock)) / 1000);
    if (!Number.isFinite(server.getTime()) || Math.abs(drift) > 2_147_483_647 ||
      (body.lastBackupAt !== null && Date.parse(body.lastBackupAt) > server.getTime() + 300000)) return errorResponse("invalid_request", 400);
    const [announcements, releases, support] = await Promise.all([
      deps.db.announcements(payload.salon, serverTime), deps.db.releases(body.platform, c.releaseChannel), deps.db.supportGranted(payload.salon),
    ]);
    const bucket = await rolloutBucket(c.salonCode);
    const release = releases.find((row) => typeof row.rollout_percent === "number" && bucket < row.rollout_percent) || null;
    await deps.db.record({ salonId: payload.salon, deviceId: payload.device, appVersion: body.appVersion,
      pendingSyncCount: body.pendingSyncCount, clockDriftSeconds: drift, errorCount24h: body.errorCount24h,
      dbSizeMb: body.dbSizeMb, lastBackupAt: body.lastBackupAt, lastBackupStatus: body.lastBackupStatus, serverTime });
    const token = await deps.sign({ salon: payload.salon, device: payload.device, plan: c.plan, features: c.features,
      display_name: c.displayName, paid_until: new Date(c.paidUntil).toISOString(), read_only_after: new Date(c.readOnlyAfter).toISOString(),
      lock_after: new Date(c.lockAfter).toISOString(), suspended: c.viewSuspended || ["suspended", "terminated"].includes(c.salonStatus),
      issued_at: serverTime, valid_until: new Date(server.getTime() + 14 * 86400000).toISOString(), kid: deps.kid });
    return jsonResponse({ token, server_time: serverTime, branding: { display_name: c.displayName, logo_url: c.logoUrl },
      features: c.features, state: c.state, announcements, release, support_grant_active: support });
  } catch { return errorResponse("internal_error", 500); }
}

export class PostgRestHeartbeatDb implements HeartbeatDatabase {
  constructor(private readonly baseUrl: string, private readonly serviceRoleKey: string, private readonly fetcher: typeof fetch = fetch) {}
  private call(path: string, init: RequestInit = {}) {
    return this.fetcher(`${this.baseUrl.replace(/\/$/, "")}${path}`, { ...init, headers: {
      ...init.headers, authorization: `Bearer ${this.serviceRoleKey}`, apikey: this.serviceRoleKey, "content-type": "application/json",
    } });
  }
  private async rows(path: string): Promise<Record<string, any>[]> {
    const response = await this.call(path), rows = response.ok ? await response.json() : null;
    if (!response.ok || !Array.isArray(rows)) throw new Error("Heartbeat database read failed");
    return rows;
  }
  private async one(path: string): Promise<Record<string, any>> {
    const rows = await this.rows(path);
    if (rows.length !== 1) throw new Error("Heartbeat configuration failed");
    return rows[0];
  }
  async context(salonId: string, deviceId: string): Promise<HeartbeatContext | null> {
    const id = encodeURIComponent(salonId), device = encodeURIComponent(deviceId);
    const devices = await this.rows(`/devices?id=eq.${device}&salon_id=eq.${id}&select=is_revoked`);
    if (devices.length === 0 || devices[0].is_revoked) return null;
    if (devices.length !== 1) throw new Error("Heartbeat device lookup failed");
    const [s, l, p] = await Promise.all([
      this.one(`/salons?id=eq.${id}&select=code,display_name,logo_url,release_channel,status`),
      this.one(`/v_license_state?salon_id=eq.${id}&select=paid_until,read_only_after,lock_after,suspended,features,state`),
      this.one(`/licenses?salon_id=eq.${id}&select=plan:plans(code)`),
    ]);
    return { salonCode: s.code, displayName: s.display_name, logoUrl: s.logo_url, releaseChannel: s.release_channel,
      salonStatus: s.status, plan: p.plan.code, features: l.features, paidUntil: l.paid_until, readOnlyAfter: l.read_only_after,
      lockAfter: l.lock_after, viewSuspended: l.suspended, state: l.state, deviceRevoked: devices[0].is_revoked };
  }
  async record(r: HealthReport): Promise<void> {
    const device = await this.call(`/devices?id=eq.${encodeURIComponent(r.deviceId)}&salon_id=eq.${encodeURIComponent(r.salonId)}&is_revoked=eq.false`, {
      method: "PATCH", headers: { Prefer: "return=representation" }, body: JSON.stringify({ app_version: r.appVersion,
        pending_sync_count: r.pendingSyncCount, clock_drift_seconds: r.clockDriftSeconds, last_seen_at: r.serverTime }),
    });
    const changed = device.ok ? await device.json() : [];
    if (!device.ok || !Array.isArray(changed) || changed.length !== 1) throw new Error("Heartbeat device update failed");
    const health = await this.call("/salon_health?on_conflict=salon_id", { method: "POST", headers: { Prefer: "resolution=merge-duplicates,return=minimal" },
      body: JSON.stringify({ salon_id: r.salonId, reported_at: r.serverTime, app_version: r.appVersion, db_size_mb: r.dbSizeMb,
        error_count_24h: r.errorCount24h, pending_sync_total: r.pendingSyncCount, last_backup_at: r.lastBackupAt, last_backup_status: r.lastBackupStatus }) });
    if (!health.ok) throw new Error("Heartbeat health update failed");
  }
  async announcements(salonId: string, serverTime: string): Promise<Record<string, unknown>[]> {
    const at = encodeURIComponent(serverTime), salon = encodeURIComponent(salonId);
    return await this.rows(`/announcements?is_active=eq.true&or=(target_salon_id.is.null,target_salon_id.eq.${salon})&starts_at=lte.${at}&or=(ends_at.is.null,ends_at.gt.${at})&select=id,title,body,target_salon_id,starts_at,ends_at&order=starts_at.desc&limit=50`);
  }
  async releases(platform: string, channel: string): Promise<Record<string, unknown>[]> {
    return await this.rows(`/app_releases?is_active=eq.true&platform=eq.${encodeURIComponent(platform)}&channel=eq.${encodeURIComponent(channel)}&select=platform,version,channel,min_required,release_notes,download_url,sha256,signature,rollout_percent,published_at&order=published_at.desc`);
  }
  async supportGranted(salonId: string): Promise<boolean> {
    const response = await this.call("/rpc/has_support_grant", { method: "POST", body: JSON.stringify({ p_salon: salonId }) });
    const granted = response.ok ? await response.json() : null;
    if (!response.ok || typeof granted !== "boolean") throw new Error("Heartbeat support-grant lookup failed");
    return granted;
  }
}
