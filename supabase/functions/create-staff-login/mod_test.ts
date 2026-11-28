import {
  createStaffLogin,
  normalizeStaffCnic,
  PostgRestStaffLoginAdmin,
  PostgRestStaffLoginCentral,
  temporaryPassword,
  type StaffLoginAdmin,
  type StaffLoginCentral,
  type StaffTarget,
} from "./mod.ts";
import { decryptSalonSecret, encryptSalonSecret } from "../shared/salon_secrets.ts";
import { type LicensePayload, signLicenseToken } from "../shared/license_token.ts";
import { assert, psql, serviceJwt } from "../shared/harness_test.ts";

const salon = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaa44";
const device = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbb44";
const ownerStaff = "22222222-0000-0000-0000-000000000001";
const targetManager = "44444444-0000-0000-0000-000000000041";
const otherManager = "44444444-0000-0000-0000-000000000042";
const targetHelper = "44444444-0000-0000-0000-000000000043";
const password = "test-only-one-time-password";
const managerCnic = "5210112345671", otherManagerCnic = "5210112345672", helperCnic = "5210112345673";
const secretsKey = btoa(String.fromCharCode(...new Uint8Array(32).fill(7)));
const payload: LicensePayload = {
  salon, device, plan: "pro", features: {}, display_name: "Test", paid_until: "2027-01-01T00:00:00Z",
  read_only_after: "2027-01-08T00:00:00Z", lock_after: "2027-01-15T00:00:00Z", suspended: false,
  issued_at: "2026-11-25T00:00:00Z", valid_until: "2026-12-09T00:00:00Z", kid: "staff-test",
};
function request(extra: Record<string, unknown> = {}) {
  return new Request("http://localhost/create-staff-login", { method: "POST", body: JSON.stringify({
    token: extra.token, salon_jwt: "caller-jwt", salon_id: salon, staff_id: targetManager,
    email: "new.manager@example.test", role: "manager", cnic: "52101-1234567-1", ...extra,
  }) });
}
function target(role = "manager"): StaffTarget {
  return { id: targetManager, role, isActive: true, authUserId: null, cnic: managerCnic };
}
async function fixture(callerRole = "owner", initialTarget = target()) {
  const pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey));
  const audits: unknown[] = [], created: string[] = [], deletions: string[] = [], auditFallback: string[] = [];
  let current = { ...initialTarget }, authCalls = 0;
  const central: StaffLoginCentral = {
    connection: () => Promise.resolve({ url: "http://salon", restUrl: "http://salon/rest/v1", anonKey: "anon", encryptedServiceRoleKey: "encrypted" }),
    audit: (row) => { audits.push(row); return Promise.resolve(); },
  };
  const admin: StaffLoginAdmin = {
    caller: () => Promise.resolve({ id: ownerStaff, role: callerRole, isActive: true, authUserId: "caller-auth" }),
    target: () => Promise.resolve({ ...current }),
    createAuthUser: (email) => { authCalls++; created.push(email); return Promise.resolve("new-auth-id"); },
    link: (_id, authId) => { current = { ...current, authUserId: authId }; return Promise.resolve(true); },
    deleteAuthUser: (id) => { deletions.push(id); return Promise.resolve(); },
  };
  const deps = {
    central, admin: () => admin, decrypt: () => Promise.resolve("service-key"), secretsKey,
    publicKeysByKid: { "staff-test": publicKey }, clock: () => new Date("2026-11-25T12:00:00Z"), password: () => password,
    auditFallback: (message: string) => { auditFallback.push(message); },
  };
  const token = await signLicenseToken(payload, pair.privateKey);
  return { deps, admin, audits, created, deletions, auditFallback, token, sign: (value: LicensePayload) => signLicenseToken(value, pair.privateKey), authCalls: () => authCalls, current: () => current };
}

Deno.test("STF-01 SEC-05 CNIC TypeScript parity with Salon.Core Normalization.Cnic vectors", () => {
  for (const [input, output] of [["42101-1234567-1", "4210112345671"], ["4210112345671", "4210112345671"], ["421011234567-1", "4210112345671"]]) {
    assert(normalizeStaffCnic(input) === output);
  }
  for (const input of ["42101-123456-1", "42101--1234567-1", "42101123456712", "42101-1234567-X", "42101 1234567 1"]) {
    try { normalizeStaffCnic(input); throw new Error("accepted malformed CNIC"); } catch (error) { assert((error as Error).message !== "accepted malformed CNIC"); }
  }
  assert(temporaryPassword().length >= 22);
});

Deno.test("STF-06 SEC-01 SEC-06 SEC-07 owner creates manager once and repeat conflicts without credential leakage", async () => {
  const f = await fixture();
  const response = await createStaffLogin(request({ token: f.token }), f.deps);
  assert(response.status === 200 && response.headers.get("cache-control") === "no-store");
  const body = await response.json();
  assert(body.staff_id === targetManager && body.auth_user_id === "new-auth-id" && body.temporary_password === password);
  assert(f.current().authUserId === "new-auth-id" && f.authCalls() === 1 && f.audits.length === 2);
  const repeated = await createStaffLogin(request({ token: f.token }), f.deps);
  const repeatedText = await repeated.text();
  assert(repeated.status === 409 && repeatedText === '{"error":"conflict"}' && f.authCalls() === 1);
  const serialized = JSON.stringify({ audits: f.audits, repeated: repeatedText });
  for (const forbidden of [password, f.token, "caller-jwt", "service-key", managerCnic, "new.manager@example.test"]) assert(!serialized.includes(forbidden));
});

Deno.test("STF-06 SEC-07 R4S-2 final audit outage cannot strand a linked account", async () => {
  const f = await fixture(), audit = f.deps.central.audit;
  f.deps.central.audit = (row) => row.outcome === "allowed" ? Promise.reject(new Error("test-only final audit outage")) : audit(row);
  const response = await createStaffLogin(request({ token: f.token }), f.deps);
  const text = await response.text();
  assert(response.status === 200, `linked account returned ${response.status}: ${text}`);
  const body = JSON.parse(text);
  assert(body.auth_user_id === "new-auth-id" && body.temporary_password === password && f.current().authUserId === "new-auth-id");
  assert(f.auditFallback.join() === "create_staff_login_audit_failure count=1");
  assert(f.audits.length === 1 && !JSON.stringify(f.auditFallback).includes(password));
});

Deno.test("STF-06 SEC-02 R4S-8 duplicate Auth email is a conflict not an internal error", async () => {
  const f = await fixture();
  const duplicate = new PostgRestStaffLoginAdmin({ url: "http://salon", restUrl: "http://salon/rest/v1", anonKey: "anon", encryptedServiceRoleKey: "encrypted" }, "service-key", () => Promise.resolve(new Response(JSON.stringify({ error_code: "user_already_exists", msg: "User already registered" }), { status: 422, headers: { "content-type": "application/json" } })));
  const realCreate = duplicate.createAuthUser.bind(duplicate);
  f.deps.admin = () => ({ ...f.admin, createAuthUser: (email, clearPassword) => realCreate(email, clearPassword) });
  const response = await createStaffLogin(request({ token: f.token }), f.deps);
  assert(response.status === 409 && await response.text() === '{"error":"conflict"}' && f.current().authUserId === null);
});

Deno.test("STF-06 SEC-02 SEC-07 manager creates helpers only and forged cross salon or helper callers refuse", async () => {
  for (const [caller, candidate, expected] of [["manager", target("helper"), 200], ["manager", target("manager"), 403], ["manager", target("owner"), 403], ["helper", target("helper"), 403], ["owner", target("owner"), 403]] as const) {
    const f = await fixture(caller, candidate);
    const response = await createStaffLogin(request({ token: f.token, role: candidate.role === "owner" ? "manager" : candidate.role }), f.deps);
    assert(response.status === expected && f.authCalls() === (expected === 200 ? 1 : 0), `matrix ${caller}/${candidate.role}: HTTP ${response.status}, auth calls ${f.authCalls()}`);
  }
  const f = await fixture();
  f.deps.central.connection = () => Promise.resolve(null);
  assert((await createStaffLogin(request({ token: f.token }), f.deps)).status === 401);
  const wrongSalon = await fixture();
  const cross = await createStaffLogin(request({ token: wrongSalon.token, salon_id: crypto.randomUUID() }), wrongSalon.deps);
  assert(cross.status === 403 && wrongSalon.authCalls() === 0);
  const forged = await fixture(); forged.deps.admin = () => { throw new Error("admin must not be constructed for an unverified caller"); };
  const forgedToken = forged.token.slice(0, -1) + (forged.token.endsWith("A") ? "B" : "A");
  const invalid = await createStaffLogin(request({ token: forgedToken }), forged.deps);
  assert(invalid.status === 401 && forged.authCalls() === 0);
  const locked = await fixture(), lockedToken = await locked.sign({ ...payload, paid_until: "2026-11-01T00:00:00Z", read_only_after: "2026-11-25T11:00:00Z", lock_after: "2026-11-26T00:00:00Z" });
  assert((await createStaffLogin(request({ token: lockedToken }), locked.deps)).status === 403 && locked.authCalls() === 0);
  const mismatch = await fixture();
  assert((await createStaffLogin(request({ token: mismatch.token, cnic: otherManagerCnic }), mismatch.deps)).status === 403 && mismatch.authCalls() === 0);
  const missingDevice = new PostgRestStaffLoginCentral("http://127.0.0.1:3000", "test-only", () => Promise.resolve(new Response("[]", { status: 200 })));
  assert(await missingDevice.connection(salon, device) === null);
  const race = await fixture(); race.admin.link = () => Promise.resolve(false);
  assert((await createStaffLogin(request({ token: race.token }), race.deps)).status === 409 && race.deletions.join() === "new-auth-id");
});

Deno.test("STF-06 SEC-05 SEC-06 bounded input and injection strings fail before Auth creation", async () => {
  const f = await fixture();
  for (const extra of [{ email: "not-an-email" }, { email: "x@y.test<script>" }, { email: "x@y.test' OR 1=1--" },
    { role: "owner" }, { role: "manager;delete" }, { staff_id: "not-a-uuid" }, { salon_jwt: "x".repeat(17000) },
    { cnic: "42101-123456-1" }, { password: "client-supplied" }]) {
    const response = await createStaffLogin(request({ token: f.token, ...extra }), f.deps);
    assert(response.status === 400 && await response.text() === '{"error":"invalid_request"}');
  }
  assert(f.authCalls() === 0);
});

Deno.test("STF-06 SEC-01 SEC-02 SEC-06 SEC-07 real harness owner manager helper conflict forged and cross salon", async () => {
  const jwt = await serviceJwt(), pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const runStarted = new Date().toISOString(), unverifiedMessage = "create_staff_login outcome=refused count=1 actor_staff_id=unverified";
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey));
  const encrypted = await encryptSalonSecret(jwt, secretsKey, salon);
  const central = new PostgRestStaffLoginCentral("http://127.0.0.1:3000", jwt, fetch, "");
  const cleanupCentral = `delete from public.error_logs where salon_id='${salon}' or device_id='${device}' or (salon_id is null and device_id is null and message='${unverifiedMessage}' and created_at>='${runStarted}'); delete from public.salons where id='${salon}';`;
  const cleanupSalon = `delete from public.staff where id in ('${targetManager}','${otherManager}','${targetHelper}'); delete from auth.users where email like 'staff-login-%@example.test'; delete from public.audit_log where record_id in ('${targetManager}','${otherManager}','${targetHelper}');`;
  await psql(cleanupCentral); await psql(cleanupSalon, "salon");
  try {
    await psql(`insert into public.salons(id,code,name,display_name,supabase_url,supabase_anon_key,status) values('${salon}','staff-login-test','Test','Test','http://127.0.0.1:3001','test-public-anon','active'); insert into public.devices(id,salon_id,name,machine_fingerprint) values('${device}','${salon}','Test PC','${"e".repeat(64)}'); insert into public.salon_secrets(salon_id,service_role_key_encrypted) values('${salon}','${encrypted}');`);
    await psql(`insert into public.staff(id,full_name,role) values('${targetManager}','Test Manager One','manager'),('${otherManager}','Test Manager Two','manager'),('${targetHelper}','Test Helper','helper'); insert into public.staff_private(staff_id,cnic) values('${targetManager}','${managerCnic}'),('${otherManager}','${otherManagerCnic}'),('${targetHelper}','${helperCnic}');`, "salon");
    const createdPasswords: string[] = [], createdEmails: string[] = [];
    const deps = {
      central, secretsKey, publicKeysByKid: { "staff-test": publicKey }, clock: () => new Date("2026-11-25T12:00:00Z"), password: temporaryPassword,
      decrypt: decryptSalonSecret,
      admin: (connection: ConstructorParameters<typeof PostgRestStaffLoginAdmin>[0], key: string) => {
        const real = new PostgRestStaffLoginAdmin(connection, key);
        return {
          caller: (token: string) => real.caller(token), target: (id: string) => real.target(id), link: (id: string, auth: string) => real.link(id, auth),
          createAuthUser: async (email: string, clearPassword: string) => {
            createdEmails.push(email); createdPasswords.push(clearPassword); const id = crypto.randomUUID();
            await psql(`insert into auth.users(id,email) values('${id}','${email}');`, "salon"); return id;
          },
          deleteAuthUser: async (id: string) => { await psql(`delete from auth.users where id='${id}';`, "salon"); },
        };
      },
    };
    const token = await signLicenseToken(payload, pair.privateKey);
    const ownerJwt = await serviceJwt("11111111-0000-0000-0000-000000000001", "authenticated");
    const managerJwt = await serviceJwt("11111111-0000-0000-0000-000000000002", "authenticated");
    const helperJwt = await serviceJwt("11111111-0000-0000-0000-000000000004", "authenticated");
    const created = await createStaffLogin(request({ token, salon_jwt: ownerJwt, email: "staff-login-manager@example.test" }), deps);
    assert(created.status === 200 && (await created.json()).temporary_password, `real owner create: HTTP ${created.status}`);
    assert((await psql(`select auth_user_id is not null from public.staff where id='${targetManager}';`, "salon")) === "t");
    assert((await createStaffLogin(request({ token, salon_jwt: ownerJwt, email: "staff-login-manager@example.test" }), deps)).status === 409);
    assert((await createStaffLogin(request({ token, salon_jwt: managerJwt, staff_id: otherManager, email: "staff-login-other@example.test" }), deps)).status === 403);
    assert((await createStaffLogin(request({ token, salon_jwt: helperJwt, staff_id: targetHelper, role: "helper", cnic: helperCnic, email: "staff-login-helper@example.test" }), deps)).status === 403);
    const helper = await createStaffLogin(request({ token, salon_jwt: managerJwt, staff_id: targetHelper, role: "helper", cnic: helperCnic, email: "staff-login-helper@example.test" }), deps);
    assert(helper.status === 200);
    assert((await createStaffLogin(request({ token, salon_jwt: ownerJwt + "forged", staff_id: otherManager, email: "staff-login-other@example.test" }), deps)).status === 401);
    assert((await createStaffLogin(request({ token, salon_jwt: ownerJwt, salon_id: crypto.randomUUID(), staff_id: otherManager, email: "staff-login-other@example.test" }), deps)).status === 403);
    assert(createdEmails.length === 2 && createdPasswords.every((value) => value.length >= 22));
    const logs = await psql(`select coalesce(string_agg(message,' '),'') from public.error_logs where device_id='${device}';`);
    assert(logs.includes("outcome=allowed") && logs.includes("outcome=refused"));
    for (const forbidden of [...createdEmails, ...createdPasswords, managerCnic, otherManagerCnic, helperCnic, token, ownerJwt, jwt]) assert(!logs.includes(forbidden));
  } finally { await psql(cleanupCentral); await psql(cleanupSalon, "salon"); }
});
