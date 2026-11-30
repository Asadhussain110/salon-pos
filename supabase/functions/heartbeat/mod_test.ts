import { heartbeat, type HeartbeatContext, type HeartbeatDatabase, type HealthReport } from "./mod.ts";
import { type LicensePayload, signLicenseToken, verifyLicenseToken } from "../shared/license_token.ts";
import { assert, psql, serviceJwt, ensureSupportGrantMigration } from "../shared/harness_test.ts";
import { PostgRestHeartbeatDb } from "./mod.ts";
import { supportGrant, PostgRestSupportGrantStore } from "../support-grant/mod.ts";
import { PostgRestStaffLoginAdmin, PostgRestStaffLoginCentral } from "../create-staff-login/mod.ts";
import { decryptSalonSecret, encryptSalonSecret } from "../shared/salon_secrets.ts";

const now = () => new Date("2026-11-25T12:00:00.000Z");
const salon = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaa4", device = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbb4";
const context: HeartbeatContext = {
  salonCode: "heartbeat-test", displayName: "Heartbeat Salon", logoUrl: null, releaseChannel: "stable", salonStatus: "active",
  plan: "pro", features: { barcode: true }, paidUntil: "2027-01-01T00:00:00Z", readOnlyAfter: "2027-01-08T00:00:00Z",
  lockAfter: "2027-01-15T00:00:00Z", viewSuspended: false, state: "active", deviceRevoked: false,
};
const payload: LicensePayload = {
  salon, device, plan: "pro", features: { barcode: true }, display_name: "Heartbeat Salon",
  paid_until: context.paidUntil, read_only_after: context.readOnlyAfter, lock_after: context.lockAfter, suspended: false,
  issued_at: "2026-10-27T12:00:00.000Z", valid_until: "2026-11-10T12:00:00.000Z", kid: "heartbeat-test",
};
async function fixture(overrides: Partial<HeartbeatContext> = {}) {
  const pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey));
  const reports: HealthReport[] = [];
  const db: HeartbeatDatabase = {
    context: () => Promise.resolve({ ...context, ...overrides }), record: (row) => { reports.push(row); return Promise.resolve(); },
    announcements: () => Promise.resolve([]), releases: () => Promise.resolve([]), supportGranted: () => Promise.resolve(false),
  };
  const sign = (value: LicensePayload) => signLicenseToken(value, pair.privateKey);
  return { pair, db, reports, sign, token: await sign(payload), deps: { db, clock: now, publicKeysByKid: { "heartbeat-test": publicKey }, kid: "heartbeat-test", sign } };
}
function request(token: string, extra: Record<string, unknown> = {}) {
  return new Request("http://localhost/heartbeat", { method: "POST", body: JSON.stringify({
    token, app_version: "1.2.3", platform: "windows", pending_sync_count: 4, local_clock: "2026-11-25T12:00:02.000Z",
    error_count_24h: 3, local_db_size_mb: 42.5, last_backup_at: "2026-11-25T01:00:00.000Z", last_backup_status: "success", ...extra,
  }) });
}
async function expiredToken(sign: (p: LicensePayload) => Promise<string>, days: number) {
  const valid = new Date(now().getTime() - days * 86400000);
  return await sign({ ...payload, valid_until: valid.toISOString(), issued_at: new Date(valid.getTime() - 14 * 86400000).toISOString() });
}

Deno.test("LIC-02 LIC-06 heartbeat refreshes valid and 59-day tokens and fails every 61-day or forged token identically", async () => {
  const f = await fixture();
  for (const token of [f.token, await expiredToken(f.sign, 59)]) {
    const response = await heartbeat(request(token), f.deps);
    assert(response.status === 200 && response.headers.get("cache-control") === "no-store");
    const body = await response.json();
    assert(body.server_time === now().toISOString() && body.state === "active" && body.support_grant_active === false);
    assert(body.branding.display_name === context.displayName && body.features.barcode === true);
    const refreshed = await verifyLicenseToken(body.token, f.deps.publicKeysByKid, now());
    assert(refreshed.valid_until === "2026-12-09T12:00:00.000Z" && refreshed.suspended === false);
  }
  const forged = `${f.token.slice(0, -1)}${f.token.endsWith("A") ? "B" : "A"}`;
  const wrongKid = await f.sign({ ...payload, kid: "unknown" });
  const hmac = await crypto.subtle.importKey("raw", new TextEncoder().encode("wrong-algorithm"), { name: "HMAC", hash: "SHA-512" }, false, ["sign"]);
  const wrongBytes = new Uint8Array(await crypto.subtle.sign("HMAC", hmac, new TextEncoder().encode(f.token.split(".")[0])));
  const wrongAlgorithm = `${f.token.split(".")[0]}.${btoa(String.fromCharCode(...wrongBytes)).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "")}`;
  for (const token of [await expiredToken(f.sign, 61), forged, wrongKid, wrongAlgorithm, "not-a-token"]) {
    const response = await heartbeat(request(token), f.deps);
    assert(response.status === 401 && await response.text() === '{"error":"invalid_token"}');
  }
  assert(f.reports.length === 2);
});

Deno.test("LIC-10 revoked or unknown device is refused before health writes and suspended salon locks now", async () => {
  const revoked = await fixture({ deviceRevoked: true });
  let signed = false;
  const response = await heartbeat(request(revoked.token), { ...revoked.deps, sign: (p) => { signed = true; return revoked.sign(p); } });
  assert(response.status === 401 && await response.text() === '{"error":"invalid_token"}' && !signed && revoked.reports.length === 0);
  let reads = 0;
  const adapter = new PostgRestHeartbeatDb("http://127.0.0.1:3000", "test-only", () => {
    reads++;
    return reads === 1 ? Promise.resolve(new Response('[{"is_revoked":true}]', { status: 200 })) : Promise.reject(new Error("revoked device caused a configuration read"));
  });
  assert(await adapter.context(salon, device) === null && reads === 1);
  const missing = await fixture(); missing.db.context = () => Promise.resolve(null);
  assert((await heartbeat(request(missing.token), missing.deps)).status === 401 && missing.reports.length === 0);
  const suspended = await fixture({ salonStatus: "suspended", state: "locked" });
  const body = await (await heartbeat(request(suspended.token), suspended.deps)).json();
  assert(body.state === "locked" && body.token);
  const { verifyLicenseToken } = await import("../shared/license_token.ts");
  assert((await verifyLicenseToken(body.token, suspended.deps.publicKeysByKid, now())).suspended === true);
});

Deno.test("SEC-06 heartbeat validates counts and stores numeric drift and backup status only", async () => {
  const f = await fixture(), response = await heartbeat(request(f.token), f.deps);
  assert(response.status === 200 && f.reports.length === 1);
  const row = f.reports[0];
  assert(row.clockDriftSeconds === -2 && row.pendingSyncCount === 4 && row.errorCount24h === 3 && row.dbSizeMb === 42.5);
  assert(row.lastBackupStatus === "success" && !JSON.stringify(row).includes(f.token));
  for (const extra of [{ pending_sync_count: -1 }, { error_count_24h: 1.5 }, { local_db_size_mb: 1e12 },
    { app_version: "x".repeat(100) }, { local_clock: "not-a-date" }, { last_backup_status: "raw client text" },
    { last_backup_at: "2026-11-26T12:00:00.000Z" }]) {
    const invalid = await heartbeat(request(f.token, extra), f.deps);
    assert(invalid.status === 400 && await invalid.text() === '{"error":"invalid_request"}');
  }
  assert(f.reports.length === 1);
});

Deno.test("LIC-09 rollout buckets filter newest releases and stored signature fields pass through", async () => {
  const f = await fixture();
  const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(context.salonCode)));
  const bucket = new DataView(digest.buffer).getUint32(0) % 100;
  f.db.releases = () => Promise.resolve([
    { version: "2.0.0", channel: "stable", rollout_percent: bucket, sha256: "excluded-sha", signature: "excluded-sig" },
    { version: "1.9.0", channel: "stable", rollout_percent: bucket + 1, sha256: "stored-sha", signature: "stored-sig" },
  ]);
  f.db.announcements = () => Promise.resolve([{ id: "announcement-id", title: "Maintenance", body: "Tonight" }]);
  f.db.supportGranted = () => Promise.resolve(true);
  const body = await (await heartbeat(request(f.token), f.deps)).json();
  assert(body.release.version === "1.9.0" && body.release.sha256 === "stored-sha" && body.release.signature === "stored-sig");
  assert(body.announcements.length === 1 && body.support_grant_active === true);
  f.db.releases = () => Promise.resolve([{ version: "2.0.0", rollout_percent: bucket }]);
  assert((await (await heartbeat(request(f.token), f.deps)).json()).release === null);
});

Deno.test("LIC-09 R4S-14 announcements adapter returns at most newest fifty", async () => {
  let called = "";
  const adapter = new PostgRestHeartbeatDb("http://central", "test-only", (input) => {
    called = String(input);
    return Promise.resolve(new Response("[]", { status: 200, headers: { "content-type": "application/json" } }));
  });
  assert((await adapter.announcements(salon, now().toISOString())).length === 0);
  const url = new URL(called);
  assert(url.searchParams.get("limit") === "50" && url.searchParams.get("order") === "starts_at.desc", `unbounded announcements query: ${called}`);
});

Deno.test("LIC-02 LIC-06 LIC-09 LIC-10 ADM-13 SEC-06 real PostgREST heartbeat health rollout suspension and expiry", async () => {
  await ensureSupportGrantMigration();
  const instant = new Date(), clock = () => new Date(instant);
  const f = await fixture(), jwt = await serviceJwt(), db = new PostgRestHeartbeatDb("http://127.0.0.1:3000", jwt);
  const releaseTag = crypto.randomUUID().slice(0, 8), excludedVersion = `92.0.0-${releaseTag}`, storedVersion = `91.9.0-${releaseTag}`, wrongChannelVersion = `93.0.0-${releaseTag}`;
  const otherSalon = "88888888-8888-4888-8888-888888888888";
  const cleanup = `delete from public.announcements where title in ('Heartbeat Global','Heartbeat Salon','Heartbeat Expired','Heartbeat Other Salon'); delete from public.app_releases where (platform,version,channel,sha256) in (('windows','${excludedVersion}','stable','excluded-sha'),('windows','${storedVersion}','stable','stored-sha'),('windows','${wrongChannelVersion}','beta','wrong-channel')); delete from public.salons where id in ('${salon}','${otherSalon}');`;
  await psql(cleanup);
  try {
    await psql(`insert into public.salons(id,code,name,display_name,supabase_url,supabase_anon_key,status) values('${salon}','heartbeat-test','Heartbeat Test','Heartbeat Salon','http://127.0.0.1:3001','test-public-anon','active'); insert into public.licenses(salon_id,plan_id,paid_until,features) select '${salon}',id,now()+interval '30 days','{"barcode":true}' from public.plans where code='basic'; insert into public.devices(id,salon_id,name,machine_fingerprint,platform) values('${device}','${salon}','Test PC','${"d".repeat(64)}','windows');`);
    const grantKey = btoa(String.fromCharCode(...new Uint8Array(32).fill(7))), encrypted = await encryptSalonSecret(jwt, grantKey, salon);
    await psql(`insert into public.salon_secrets(salon_id,service_role_key_encrypted) values('${salon}','${encrypted}');`);
    const deps = { ...f.deps, db, clock };
    const at = (days: number) => new Date(instant.getTime() + days * 86400000).toISOString();
    const currentPayload = { ...payload, paid_until: at(30), read_only_after: at(37), lock_after: at(44) };
    const current = await f.sign({ ...currentPayload, issued_at: instant.toISOString(), valid_until: at(14) });
    const liveRequest = (token: string) => request(token, { local_clock: at(2 / 86400), last_backup_at: at(-1 / 24) });
    const response = await heartbeat(liveRequest(current), deps);
    assert(response.status === 200);
    const refreshedBody = await response.json();
    assert((await verifyLicenseToken(refreshedBody.token, f.deps.publicKeysByKid, clock())).device === device);
    const deviceHealth = await psql(`select pending_sync_count||':'||clock_drift_seconds from public.devices where id='${device}';`);
    assert(deviceHealth === "4:-2", `expected device health "4:-2", got "${deviceHealth}"`);
    assert((await psql(`select error_count_24h||':'||pending_sync_total||':'||db_size_mb||':'||last_backup_status from public.salon_health where salon_id='${salon}';`)) === "3:4:42.50:success");
    const old = await f.sign({ ...currentPayload, issued_at: at(-73), valid_until: at(-59) });
    assert((await heartbeat(liveRequest(old), deps)).status === 200);
    const ancient = await f.sign({ ...currentPayload, issued_at: at(-75), valid_until: at(-61) });
    assert((await heartbeat(liveRequest(ancient), deps)).status === 401);
    await psql(`update public.devices set is_revoked=true,revoked_at=now() where id='${device}';`);
    assert((await heartbeat(liveRequest(current), deps)).status === 401);
    await psql(`update public.devices set is_revoked=false,revoked_at=null where id='${device}'; update public.salons set status='suspended' where id='${salon}';`);
    const locked = await (await heartbeat(liveRequest(current), deps)).json();
    assert(locked.state === "locked" && (await verifyLicenseToken(locked.token, f.deps.publicKeysByKid, clock())).suspended === true);
    await psql(`update public.salons set status='active' where id='${salon}';`);
    const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode("heartbeat-test")));
    const bucket = new DataView(digest.buffer).getUint32(0) % 100;
    await psql(`insert into public.salons(id,code,name,display_name,supabase_url,supabase_anon_key,status) values('${otherSalon}','heartbeat-other','Other','Other Salon','http://127.0.0.1:3001','test-public-anon','active'); insert into public.announcements(title,body,target_salon_id,starts_at,ends_at) values('Heartbeat Global','Global body',null,'${instant.toISOString()}',null),('Heartbeat Salon','Salon body','${salon}','${instant.toISOString()}',null),('Heartbeat Expired','No',null,'${instant.toISOString()}','${at(-1 / 24)}'),('Heartbeat Other Salon','Not this salon','${otherSalon}','${instant.toISOString()}',null); insert into public.app_releases(platform,version,channel,min_required,rollout_percent,sha256,signature,published_at) values('windows','${excludedVersion}','stable',true,${bucket},'excluded-sha','excluded-sig','${at(2)}'),('windows','${storedVersion}','stable',true,${bucket + 1},'stored-sha','stored-sig','${at(1)}'),('windows','${wrongChannelVersion}','beta',true,100,'wrong-channel','wrong-sig','${at(3)}');`);
    const granted = await supportGrant(new Request("http://localhost/support-grant", { method: "POST", body: JSON.stringify({ token: current, salon_jwt: await serviceJwt("11111111-0000-0000-0000-000000000001", "authenticated"), salon_id: salon, action: "create" }) }), {
      central: new PostgRestStaffLoginCentral("http://127.0.0.1:3000", jwt, fetch, ""), grants: new PostgRestSupportGrantStore("http://127.0.0.1:3000", jwt), secretsKey: grantKey,
      publicKeysByKid: f.deps.publicKeysByKid, clock, decrypt: decryptSalonSecret, admin: (connection, key) => new PostgRestStaffLoginAdmin(connection, key) });
    assert(granted.status === 200, `heartbeat support-grant create HTTP ${granted.status}`);
    const full = await (await heartbeat(liveRequest(current), deps)).json();
    assert(full.announcements.some((a: { title: string }) => a.title === "Heartbeat Global") && full.announcements.some((a: { title: string }) => a.title === "Heartbeat Salon") && !full.announcements.some((a: { title: string }) => a.title === "Heartbeat Other Salon") && !full.announcements.some((a: { title: string }) => a.title === "Heartbeat Expired") && full.release.version === storedVersion && full.release.sha256 === "stored-sha" && full.release.signature === "stored-sig" && full.release.min_required === true && full.support_grant_active === true);
    assert((await psql(`select count(*) from public.error_logs where salon_id='${salon}';`)) === "0");
  } finally { await psql(cleanup); }
});
