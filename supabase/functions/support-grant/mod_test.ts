import { supportGrant, PostgRestSupportGrantStore, type SupportGrantStore, type GrantStatus } from "./mod.ts";
import { PostgRestStaffLoginCentral, PostgRestStaffLoginAdmin, type StaffLoginAdmin } from "../create-staff-login/mod.ts";
import { PostgRestHeartbeatDb } from "../heartbeat/mod.ts";
import { decryptSalonSecret, encryptSalonSecret } from "../shared/salon_secrets.ts";
import { type LicensePayload, signLicenseToken } from "../shared/license_token.ts";
import { assert, psql, serviceJwt, ensureSupportGrantMigration } from "../shared/harness_test.ts";

const salon = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaa45", device = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbb45";
const owner = "11111111-0000-0000-0000-000000000001", manager = "11111111-0000-0000-0000-000000000002", helper = "11111111-0000-0000-0000-000000000004";
const secretsKey = btoa(String.fromCharCode(...new Uint8Array(32).fill(7)));
const payload: LicensePayload = { salon, device, plan: "pro", features: {}, display_name: "Test", paid_until: "2027-01-01T00:00:00Z", read_only_after: "2027-01-08T00:00:00Z", lock_after: "2027-01-15T00:00:00Z", suspended: false, issued_at: "2026-11-25T00:00:00Z", valid_until: "2026-12-09T00:00:00Z", kid: "support-test" };
function request(token: string, action = "create", extra: Record<string, unknown> = {}) {
  return new Request("http://localhost/support-grant", { method: "POST", body: JSON.stringify({ token, salon_jwt: "caller-jwt", salon_id: salon, action, ...extra }) });
}
async function fixture(role = "owner") {
  const pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey));
  let current: GrantStatus = { active: false, expiresAt: null };
  const logs: { action: string; actor: string }[] = [], writes: { grantedAt?: string; expiresAt: string }[] = [];
  const store: SupportGrantStore = {
    status: () => Promise.resolve({ ...current }),
    create: (_salon, grantedAt, expiresAt) => { writes.push({ grantedAt, expiresAt }); current = { active: true, expiresAt }; return Promise.resolve(); },
    revoke: () => { current = { active: false, expiresAt: null }; return Promise.resolve(true); },
    log: (_salon, action, actor) => { logs.push({ action, actor }); return Promise.resolve(); },
  };
  const deps = { central: new PostgRestStaffLoginCentral("http://unused", "unused", () => Promise.resolve(new Response("[]"))), grants: store, secretsKey,
    publicKeysByKid: { "support-test": publicKey }, clock: () => new Date("2026-11-25T12:00:00Z"), decrypt: () => Promise.resolve("service-key"),
    admin: () => ({ caller: () => Promise.resolve({ id: owner, role, isActive: true, authUserId: "caller-auth" }) } as unknown as StaffLoginAdmin) };
  deps.central.connection = () => Promise.resolve({ url: "http://salon", restUrl: "http://salon/rest/v1", anonKey: "anon", encryptedServiceRoleKey: "encrypted" });
  return { deps, store, logs, writes, token: await signLicenseToken(payload, pair.privateKey), sign: (p: LicensePayload) => signLicenseToken(p, pair.privateKey) };
}

Deno.test("ADM-13 SEC-07 owner creates exactly 24h reads status and revokes with named count-only audit", async () => {
  const f = await fixture();
  const created = await supportGrant(request(f.token), f.deps);
  assert(created.status === 200 && (await created.json()).expires_at === "2026-11-26T12:00:00.000Z");
  assert(f.writes.length === 1 && f.writes[0].grantedAt === "2026-11-25T12:00:00.000Z" && Date.parse(f.writes[0].expiresAt) - Date.parse(f.writes[0].grantedAt!) === 86400000);
  assert((await supportGrant(request(f.token), f.deps)).status === 409 && f.writes.length === 1);
  assert((await (await supportGrant(request(f.token, "status"), f.deps)).json()).active === true);
  assert((await supportGrant(request(f.token, "revoke"), f.deps)).status === 200);
  assert((await (await supportGrant(request(f.token, "status"), f.deps)).json()).active === false);
  assert(JSON.stringify(f.logs.map((row) => row.action)) === JSON.stringify(["grant_create_attempt", "grant_status", "grant_revoke", "grant_status"]));
  assert(f.logs.every((row) => row.actor === owner) && !JSON.stringify(f.logs).includes(f.token));
  const outage = await fixture(); outage.store.log = () => Promise.reject(new Error("audit unavailable"));
  assert((await supportGrant(request(outage.token), outage.deps)).status === 500 && outage.writes.length === 0);
});

Deno.test("ADM-13 SEC-02 manager helper cross salon forged and malformed callers refuse before grants", async () => {
  for (const role of ["manager", "helper"]) {
    const f = await fixture(role); assert((await supportGrant(request(f.token), f.deps)).status === 403 && f.logs.length === 0 && f.writes.length === 0, role);
  }
  const cross = await fixture(); assert((await supportGrant(request(cross.token, "create", { salon_id: crypto.randomUUID() }), cross.deps)).status === 403 && cross.writes.length === 0);
  const forged = await fixture(), bad = `${forged.token.slice(0, -1)}${forged.token.endsWith("A") ? "B" : "A"}`;
  assert((await supportGrant(request(bad), forged.deps)).status === 401 && forged.writes.length === 0);
  const suspended = await fixture(), token = await suspended.sign({ ...payload, suspended: true });
  assert((await supportGrant(request(token), suspended.deps)).status === 403 && suspended.writes.length === 0);
  const readOnly = await fixture(), readOnlyToken = await readOnly.sign({ ...payload, paid_until: "2026-11-01T00:00:00Z", read_only_after: "2026-11-25T11:00:00Z", lock_after: "2026-11-26T00:00:00Z" });
  assert((await supportGrant(request(readOnlyToken), readOnly.deps)).status === 403 && readOnly.writes.length === 0);
  const f = await fixture();
  for (const extra of [{ action: "extend" }, { action: "create", reason: "private free text" }, { salon_id: "bad" }, { salon_jwt: "x".repeat(17000) }]) {
    assert((await supportGrant(request(f.token, "create", extra), f.deps)).status === 400);
  }
  assert(f.logs.length === 0 && f.writes.length === 0);
});

Deno.test("ADM-13 SEC-01 SEC-02 SEC-07 real grant heartbeat revoke expiry and audit safety", async () => {
  await ensureSupportGrantMigration();
  const jwt = await serviceJwt(), pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey)), encrypted = await encryptSalonSecret(jwt, secretsKey, salon);
  const cleanup = `delete from public.salons where id='${salon}';`;
  await psql(cleanup);
  try {
    await psql(`insert into public.salons(id,code,name,display_name,supabase_url,supabase_anon_key,status) values('${salon}','support-test','Test','Test','http://127.0.0.1:3001','test-public-anon','active'); insert into public.devices(id,salon_id,name,machine_fingerprint) values('${device}','${salon}','Test PC','${"f".repeat(64)}'); insert into public.salon_secrets(salon_id,service_role_key_encrypted) values('${salon}','${encrypted}');`);
    const instant = new Date();
    const deps = { central: new PostgRestStaffLoginCentral("http://127.0.0.1:3000", jwt, fetch, ""), grants: new PostgRestSupportGrantStore("http://127.0.0.1:3000", jwt), secretsKey, publicKeysByKid: { "support-test": publicKey }, clock: () => new Date(instant), decrypt: decryptSalonSecret, admin: (connection: ConstructorParameters<typeof PostgRestStaffLoginAdmin>[0], key: string) => new PostgRestStaffLoginAdmin(connection, key) };
    const livePayload = { ...payload, issued_at: instant.toISOString(), valid_until: new Date(instant.getTime() + 14 * 86400000).toISOString() };
    const token = await signLicenseToken(livePayload, pair.privateKey), ownerJwt = await serviceJwt(owner, "authenticated"), managerJwt = await serviceJwt(manager, "authenticated");
    const liveRequest = (action = "create", salonJwt = ownerJwt) => request(token, action, { salon_jwt: salonJwt });
    const created = await supportGrant(liveRequest(), deps); assert(created.status === 200, `create HTTP ${created.status}`);
    assert((await supportGrant(liveRequest(), deps)).status === 409);
    assert((await supportGrant(liveRequest("create", managerJwt), deps)).status === 403);
    assert((await psql(`select count(*) from public.support_grants where salon_id='${salon}' and expires_at-granted_at=interval '24 hours';`)) === "1");
    const heartbeatDb = new PostgRestHeartbeatDb("http://127.0.0.1:3000", jwt);
    assert(await heartbeatDb.supportGranted(salon) === true);
    assert((await (await supportGrant(liveRequest("status"), deps)).json()).active === true);
    assert((await supportGrant(liveRequest("revoke"), deps)).status === 200 && await heartbeatDb.supportGranted(salon) === false);
    assert((await (await supportGrant(liveRequest("status"), deps)).json()).active === false);
    await psql(`insert into public.support_grants(salon_id,granted_at,expires_at) values('${salon}',now()-interval '25 hours',now()-interval '1 hour');`);
    assert((await (await supportGrant(liveRequest("status"), deps)).json()).active === false && await heartbeatDb.supportGranted(salon) === false);
    const logs = await psql(`select coalesce(string_agg(action||':'||coalesce(detail,''),' '),'') from public.support_access_log where salon_id='${salon}';`);
    assert((logs.match(/grant_create_attempt:/g) || []).length === 1 && (logs.match(/grant_revoke:/g) || []).length === 1 && (logs.match(/grant_status:/g) || []).length === 3);
    const ids = await psql(`select coalesce(string_agg(id::text,' '),'') from public.support_grants where salon_id='${salon}';`);
    for (const forbidden of [...ids.split(" "), token, ownerJwt, managerJwt, jwt, "Test PC"]) assert(!logs.includes(forbidden));
  } finally { await psql(cleanup); }
});

Deno.test("K12 ADM-15 SEC-02 migration 000 twice is unchanged and salon clients cannot read or write it", async () => {
  const migration = await Deno.readTextFile("sql/migrations/000_schema_migrations.sql");
  const normalize = (value: string) => value.replaceAll("\r\n", "\n").trim();
  assert(normalize(await Deno.readTextFile("sql/build/02_salon_template.full.sql")).includes(normalize(migration)));
  for (const database of ["central", "salon"] as const) {
    await psql(migration, database);
    const before = await psql("select version||'|'||applied_at from public.schema_migrations;", database);
    await psql(migration, database);
    assert(await psql("select version||'|'||applied_at from public.schema_migrations;", database) === before);
    assert((before.match(/000_schema_migrations/g) || []).length === 1);
    await psql("notify pgrst, 'reload schema';", database);
  }
  const headers = async (role: string) => ({ apikey: ["test", "public", "anon"].join("-"), authorization: `Bearer ${await serviceJwt(role === "anon" ? undefined : owner, role)}`, "content-type": "application/json" });
  let allowed: Response | null = null;
  for (let attempt = 0; attempt < 10; attempt++) {
    allowed = await fetch("http://127.0.0.1:3001/schema_migrations?select=version", { headers: await headers("service_role") });
    if (allowed.status !== 404) break;
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
  assert(allowed?.status === 200 && (await allowed.json()).some((row: { version: string }) => row.version === "000_schema_migrations"));
  for (const role of ["anon", "authenticated"]) {
    const read = await fetch("http://127.0.0.1:3001/schema_migrations?select=version", { headers: await headers(role) });
    assert([401, 403].includes(read.status), `${role} read HTTP ${read.status}`);
    const write = await fetch("http://127.0.0.1:3001/schema_migrations", { method: "POST", headers: await headers(role), body: JSON.stringify({ version: "client-forbidden" }) });
    assert([401, 403].includes(write.status), `${role} write HTTP ${write.status}`);
  }
});
