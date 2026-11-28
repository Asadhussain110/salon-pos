import { activate, PostgRestActivationDb } from "../activate/mod.ts";
import { createStaffLogin, PostgRestStaffLoginAdmin, PostgRestStaffLoginCentral, temporaryPassword, type SalonConnection } from "../create-staff-login/mod.ts";
import { heartbeat, PostgRestHeartbeatDb } from "../heartbeat/mod.ts";
import { supportGrant, PostgRestSupportGrantStore } from "../support-grant/mod.ts";
import { templates, PostgRestTemplatesVendor } from "../templates/mod.ts";
import { decryptSalonSecret, encryptSalonSecret } from "../shared/salon_secrets.ts";
import { type LicensePayload, signLicenseToken, verifyLicenseToken } from "../shared/license_token.ts";
import { hashActivationIp } from "../shared/activation_rate_limit.ts";
import { assert, psql, serviceJwt, ensureSupportGrantMigration } from "../shared/harness_test.ts";

const centralUrl = "http://127.0.0.1:3000", owner = "11111111-0000-0000-0000-000000000001";
const secretsKey = btoa(String.fromCharCode(...new Uint8Array(32).fill(7)));
let sequence = 0;
async function setup() {
  await ensureSupportGrantMigration();
  const runStarted = new Date().toISOString(), unverifiedMessage = "create_staff_login outcome=refused count=1 actor_staff_id=unverified";
  assert(!(await Deno.readTextFile("sql/build/02_salon_template.full.sql")).includes("create_support_grant_singleton"));
  const n = ++sequence, salonId = crypto.randomUUID(), staffId = crypto.randomUUID();
  const code = `E2E-${salonId.slice(0, 8).toUpperCase()}`, ip = `198.51.100.${n}`, fingerprint = salonId.replaceAll("-", "").padEnd(64, "a");
  const cnic = `52101${String(10000000 + n).slice(-7)}1`, email = `e2e-${n}@example.test`;
  const pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey)), kid = `e2e-${n}`;
  const jwt = await serviceJwt(), ownerJwt = await serviceJwt(owner, "authenticated"), encrypted = await encryptSalonSecret(jwt, secretsKey, salonId);
  const failureMessage = `activation_failed ip_sha256=${await hashActivationIp(ip)}`;
  const sign = (payload: LicensePayload) => signLicenseToken(payload, pair.privateKey);
  const central = new PostgRestStaffLoginCentral(centralUrl, jwt, fetch, "");
  const cleanupCentral = `delete from public.error_logs where salon_id='${salonId}' or message='${failureMessage}' or (salon_id is null and device_id is null and message='${unverifiedMessage}' and created_at>='${runStarted}'); delete from public.salons where id='${salonId}';`;
  const cleanupSalon = `delete from public.staff where id='${staffId}'; delete from public.audit_log where record_id='${staffId}'; delete from auth.users where email='${email}';`;
  await psql(cleanupCentral); await psql(cleanupSalon, "salon");
  await psql(`insert into public.salons(id,code,name,display_name,supabase_url,supabase_anon_key,status) values('${salonId}','e2e-${n}','E2E','E2E Salon','http://127.0.0.1:3001','test-public-anon','active'); insert into public.licenses(salon_id,plan_id,paid_until,features) select '${salonId}',id,now()+interval '30 days','{"barcode":true}' from public.plans where code='basic'; insert into public.activation_codes(salon_id,code_hash,expires_at) values('${salonId}',encode(extensions.digest('${code}','sha256'),'hex'),now()+interval '72 hours'); insert into public.salon_secrets(salon_id,service_role_key_encrypted) values('${salonId}','${encrypted}');`);
  await psql(`insert into public.staff(id,full_name,role) values('${staffId}','E2E Manager','manager'); insert into public.staff_private(staff_id,cnic) values('${staffId}','${cnic}');`, "salon");
  const activationDb = new PostgRestActivationDb(centralUrl, jwt), sensitive = [code, ip, fingerprint, cnic, jwt, ownerJwt];
  const responses: string[] = [];
  async function read(response: Response) {
    const text = await response.text(); responses.push(text);
    assert(!/service_role|db_password|private.?key|BEGIN [A-Z ]*PRIVATE KEY/i.test(text), `secret-shaped response: ${text}`);
    assert(!text.includes(jwt), "service credential in response");
    return { status: response.status, text, body: text ? JSON.parse(text) : null };
  }
  const request = (path: string, body: unknown) => new Request(`http://localhost/${path}`, { method: "POST", headers: path === "activate" ? { "x-forwarded-for": ip } : {}, body: JSON.stringify(body) });
  const f: any = {
    salonId, staffId, cnic, email, jwt, ownerJwt, sign, publicKey, kid, central, sensitive, responses, failureMessage, read,
    token: "", payload: null as LicensePayload | null,
    async activate(value = code) {
      sensitive.push(value);
      return await read(await activate(request("activate", { code: value, device_name: "E2E PC", machine_fingerprint_hash: fingerprint, platform: "windows" }), { db: activationDb, logs: activationDb, clock: () => new Date(), kid, sign }));
    },
    async beat(token = f.token) {
      return await read(await heartbeat(request("heartbeat", { token, app_version: "1.0.0", platform: "windows", pending_sync_count: 0, local_clock: new Date().toISOString(), error_count_24h: 0, local_db_size_mb: 1, last_backup_at: null, last_backup_status: null }), { db: new PostgRestHeartbeatDb(centralUrl, jwt), clock: () => new Date(), publicKeysByKid: { [kid]: publicKey }, kid, sign }));
    },
    deps() {
      return { central, secretsKey, publicKeysByKid: { [kid]: publicKey }, clock: () => new Date(), decrypt: decryptSalonSecret,
        admin: (connection: SalonConnection, key: string) => new PostgRestStaffLoginAdmin(connection, key) };
    },
    async staff(token = f.token, requestedSalon = salonId) {
      const real = f.deps();
      const result = await createStaffLogin(request("create-staff-login", { token, salon_jwt: ownerJwt, salon_id: requestedSalon, staff_id: staffId, email, role: "manager", cnic }), { ...real, password: temporaryPassword,
        admin: (connection: SalonConnection, key: string) => {
          const admin = new PostgRestStaffLoginAdmin(connection, key);
          return { caller: (t: string) => admin.caller(t), target: (id: string) => admin.target(id), link: (id: string, auth: string) => admin.link(id, auth),
            createAuthUser: async (address: string, password: string) => { sensitive.push(password); const id = crypto.randomUUID(); await psql(`insert into auth.users(id,email) values('${id}','${address}');`, "salon"); return id; },
            deleteAuthUser: async (id: string) => { await psql(`delete from auth.users where id='${id}';`, "salon"); } };
        } });
      return await read(result);
    },
    async templates(token = f.token, requestedSalon = salonId) {
      return await read(await templates(request("templates", { token, salon_jwt: ownerJwt, salon_id: requestedSalon }), { ...f.deps(), vendor: new PostgRestTemplatesVendor(centralUrl, jwt) }));
    },
    async grant(action: "create" | "revoke" | "status", token = f.token, requestedSalon = salonId) {
      return await read(await supportGrant(request("support-grant", { token, salon_jwt: ownerJwt, salon_id: requestedSalon, action }), { ...f.deps(), grants: new PostgRestSupportGrantStore(centralUrl, jwt) }));
    },
    async matrix(token: string, expected: number | number[], requestedSalon = salonId) {
      sensitive.push(token);
      const results = [await f.beat(token), await f.templates(token, requestedSalon), await f.staff(token, requestedSalon), await f.grant("status", token, requestedSalon)];
      for (const [index, result] of results.entries()) {
        const wanted = Array.isArray(expected) ? expected[index] : expected;
        assert(result.status === wanted, `matrix HTTP ${result.status}, expected ${wanted}: ${result.text}`);
        assert(Object.keys(result.body).join() === "error", `non-generic error: ${result.text}`);
      }
    },
    async finish() {
      try {
        const centralLogs = await psql(`select coalesce((select string_agg(coalesce(message,'')||coalesce(stack,''),' ') from public.error_logs where salon_id='${salonId}' or message='${failureMessage}'),'')||coalesce((select string_agg(action||coalesce(detail,''),' ') from public.support_access_log where salon_id='${salonId}'),'');`);
        const salonLogs = await psql(`select coalesce(string_agg(coalesce(old_data::text,'')||coalesce(new_data::text,''),' '),'') from public.audit_log where record_id='${staffId}';`, "salon");
        const logs = centralLogs + salonLogs;
        for (const secret of [...sensitive, f.token]) if (secret && secret !== cnic) assert(!logs.includes(secret), `sensitive log value: ${secret.slice(0, 12)}`);
        assert(!/service_role|db_password|BEGIN [A-Z ]*PRIVATE KEY/i.test(logs));
        assert(!responses.some((text) => sensitive.slice(0, 6).some((secret) => text.includes(secret))), "activation input or credential in a response");
      } finally { await psql(cleanupCentral); await psql(cleanupSalon, "salon"); }
    },
  };
  try {
    const activated = await f.activate(); assert(activated.status === 200, `setup activation: ${activated.text}`);
    f.token = activated.body.token; f.payload = await verifyLicenseToken(f.token, { [kid]: publicKey }); sensitive.push(f.token);
    return f;
  } catch (error) { await psql(cleanupCentral); await psql(cleanupSalon, "salon"); throw error; }
}
async function scenario(run: (f: Awaited<ReturnType<typeof setup>>) => Promise<void>) {
  const f = await setup();
  try { await run(f); } finally { await f.finish(); }
}

Deno.test("LIC-01 LIC-02 LIC-06 STF-06 ADM-11 ADM-13 SEC-01 all five functions share one real activation chain", async () => {
  await scenario(async (f) => {
    const first = await f.beat(); assert(first.status === 200 && first.body.state === "active");
    assert((await verifyLicenseToken(first.body.token, { [f.kid]: f.publicKey })).device === f.payload!.device);
    const staff = await f.staff(first.body.token); assert(staff.status === 200 && staff.body.temporary_password);
    const master = await f.templates(first.body.token); assert(master.status === 200 && master.body.import_rule.mode === "add_missing");
    assert((await f.grant("create", first.body.token)).status === 200);
    assert((await f.beat(first.body.token)).body.support_grant_active === true);
    assert((await f.grant("revoke", first.body.token)).status === 200);
    assert((await f.beat(first.body.token)).body.support_grant_active === false);
  });
});

Deno.test("LIC-03 LIC-06 ADM-05 ADM-06 E3 real heartbeat lifecycle block unblock and payment restoration", async () => {
  await scenario(async (f) => {
    for (const [days, state] of [[30, "active"], [3, "due_soon"], [-1, "grace"], [-8, "read_only"], [-20, "locked"]] as const) {
      await psql(`update public.licenses set paid_until=now()+interval '${days} days' where salon_id='${f.salonId}';`);
      const result = await f.beat(); assert(result.status === 200 && result.body.state === state, `${state}: ${result.text}`);
      const payload = await verifyLicenseToken(result.body.token, { [f.kid]: f.publicKey });
      const paid = Date.parse(payload.paid_until), readOnly = Date.parse(payload.read_only_after), locked = Date.parse(payload.lock_after);
      assert(payload.suspended === false && Math.abs(paid - Date.now() - days * 86400000) < 10000);
      assert(Math.abs(readOnly - paid - 7 * 86400000) < 1000 && Math.abs(locked - readOnly - 7 * 86400000) < 1000);
    }
    await psql(`update public.salons set status='suspended' where id='${f.salonId}';`);
    const blocked = await f.beat(); assert(blocked.body.state === "locked" && (await verifyLicenseToken(blocked.body.token, { [f.kid]: f.publicKey })).suspended);
    await psql(`update public.salons set status='active' where id='${f.salonId}'; update public.licenses set paid_until=now()+interval '30 days' where salon_id='${f.salonId}';`);
    const unblocked = await f.beat(); assert(unblocked.body.state === "active" && !(await verifyLicenseToken(unblocked.body.token, { [f.kid]: f.publicKey })).suspended);
    await psql(`update public.licenses set paid_until=now()-interval '20 days' where salon_id='${f.salonId}'; insert into public.license_payments(salon_id,amount,method,extended_until) values('${f.salonId}',1000,'bank_transfer',now()+interval '30 days');`);
    const paid = await f.beat(); assert(paid.body.state === "active" && Date.parse((await verifyLicenseToken(paid.body.token, { [f.kid]: f.publicKey })).paid_until) > Date.now());
  });
});

Deno.test("ADM-13 SEC-07 E8 no grant grant logged expiry and revoke control real diagnostics gate", async () => {
  await scenario(async (f) => {
    const db = new PostgRestHeartbeatDb(centralUrl, f.jwt);
    assert(await db.supportGranted(f.salonId) === false && (await f.beat()).body.support_grant_active === false);
    assert((await f.grant("create")).status === 200 && await db.supportGranted(f.salonId));
    assert((await psql(`select count(*) from public.support_access_log where salon_id='${f.salonId}' and action='grant_create_attempt';`)) === "1");
    await psql(`update public.support_grants set expires_at=now()-interval '1 second' where salon_id='${f.salonId}';`);
    assert(await db.supportGranted(f.salonId) === false);
    assert((await f.grant("create")).status === 200 && (await f.grant("revoke")).status === 200);
    assert(await db.supportGranted(f.salonId) === false && (await f.beat()).body.support_grant_active === false);
  });
});

Deno.test("LIC-02 LIC-10 SEC-01 SEC-02 every authenticated function has a generic adversarial-token matrix", async () => {
  await scenario(async (f) => {
    const tampered = `${f.token.slice(0, -1)}${f.token.endsWith("A") ? "B" : "A"}`;
    const wrongKid = await f.sign({ ...f.payload!, kid: "unknown" });
    const validUntil = new Date(Date.now() - 61 * 86400000), expired = await f.sign({ ...f.payload!, issued_at: new Date(validUntil.getTime() - 14 * 86400000).toISOString(), valid_until: validUntil.toISOString() });
    for (const token of [tampered, wrongKid, expired]) await f.matrix(token, 401);
    const other = crypto.randomUUID(), otherDevice = crypto.randomUUID();
    await psql(`insert into public.salons(id,code,name,display_name,supabase_url,supabase_anon_key,status) values('${other}','other-${f.kid}','Other','Other','http://127.0.0.1:3001','test-public-anon','active'); insert into public.devices(id,salon_id,name,machine_fingerprint,is_revoked,revoked_at) values('${otherDevice}','${other}','Other PC','${"b".repeat(64)}',true,now());`);
    try {
      const cross = await f.sign({ ...f.payload!, salon: other, device: otherDevice });
      await f.matrix(cross, [401, 403, 403, 403]);
      const otherLogs = await psql(`select coalesce(string_agg(message,' '),'') from public.error_logs where salon_id='${other}';`);
      assert(!otherLogs.includes(cross) && !otherLogs.includes(f.ownerJwt));
    } finally { await psql(`delete from public.salons where id='${other}';`); }
    await psql(`update public.devices set is_revoked=true,revoked_at=now() where id='${f.payload!.device}';`);
    await f.matrix(f.token, 401);
  });
});

Deno.test("SEC-09 ten failed activations per IP hash hold across the chain and the eleventh is 429", async () => {
  await scenario(async (f) => {
    assert((await f.beat()).status === 200);
    for (let i = 0; i < 10; i++) assert((await f.activate(`BAD-${i}`)).status === 400);
    assert((await f.activate("BAD-11")).status === 429);
    assert((await psql(`select count(*) from public.error_logs where salon_id is null and message='${f.failureMessage}' and created_at>=now()-interval '1 hour';`)) === "10");
    assert((await f.beat()).status === 200);
  });
});

Deno.test("ADM-13 A45-8 ten parallel creates produce exactly one active support grant", async () => {
  await scenario(async (f) => {
    const results = await Promise.all(Array.from({ length: 10 }, () => f.grant("create")));
    assert(results.filter((r) => r.status === 200).length === 1, results.map((r) => `${r.status}:${r.text}`).join(" "));
    assert(results.every((r) => r.status === 200 || (r.status === 409 && r.text === '{"error":"conflict"}')));
    const callerJwt = await serviceJwt(owner, "authenticated"), at = new Date(); f.sensitive.push(callerJwt);
    const denied = await f.read(await fetch(`${centralUrl}/rpc/create_support_grant_singleton`, { method: "POST", headers: { authorization: `Bearer ${callerJwt}`, apikey: callerJwt, "content-type": "application/json" },
      body: JSON.stringify({ p_salon: f.salonId, p_granted_at: at.toISOString(), p_expires_at: new Date(at.getTime() + 86400000).toISOString() }) }));
    assert([401, 403].includes(denied.status), `authenticated RPC HTTP ${denied.status}: ${denied.text}`);
    const auditCount = Number(await psql(`select count(*) from public.support_access_log where salon_id='${f.salonId}' and action='grant_create_attempt';`));
    assert(auditCount >= 1 && auditCount <= 10, `unexpected grant audit count ${auditCount}`);
    assert((await psql(`select count(*) from public.support_grants where salon_id='${f.salonId}' and revoked_at is null and expires_at>now();`)) === "1");
  });
});
