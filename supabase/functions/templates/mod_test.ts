import {
  type SalonConnection,
  type StaffCaller,
  type StaffLoginAdmin,
  type StaffLoginCentral,
  PostgRestStaffLoginAdmin,
  PostgRestStaffLoginCentral,
} from "../create-staff-login/mod.ts";
import { templates, PostgRestTemplatesVendor, type TemplatesVendor, type VendorMaster } from "./mod.ts";
import { decryptSalonSecret, encryptSalonSecret } from "../shared/salon_secrets.ts";
import { type LicensePayload, signLicenseToken } from "../shared/license_token.ts";
import { assert, psql, serviceJwt } from "../shared/harness_test.ts";

const salon = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaa45";
const device = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbb45";
const ownerStaff = "22222222-0000-0000-0000-000000000001";
const serviceOne = "cccccccc-0000-0000-0000-0000000000a1";
const serviceTwo = "cccccccc-0000-0000-0000-0000000000a2";
const packageOne = "cccccccc-0000-0000-0000-0000000000b1";
const longService = "cccccccc-0000-0000-0000-0000000000a4", brokenPackage = "cccccccc-0000-0000-0000-0000000000b3";
const secretsKey = btoa(String.fromCharCode(...new Uint8Array(32).fill(9)));
const payload: LicensePayload = {
  salon, device, plan: "pro", features: {}, display_name: "Test", paid_until: "2027-01-01T00:00:00Z",
  read_only_after: "2027-01-08T00:00:00Z", lock_after: "2027-01-15T00:00:00Z", suspended: false,
  issued_at: "2026-11-25T00:00:00Z", valid_until: "2026-12-09T00:00:00Z", kid: "templates-test",
};
const master: VendorMaster = {
  dropped_rows: { services: 0, packages: 0 },
  categories: ["Hair", "Skin"],
  services: [
    { admin_template_id: serviceOne, category: "Hair", name: "Vendor Haircut", default_price: "700.00", duration_minutes: 30, sort_order: 1 },
    { admin_template_id: serviceTwo, category: "Skin", name: "Vendor Facial", default_price: "2000.00", duration_minutes: null, sort_order: 0 },
  ],
  packages: [
    { admin_template_id: packageOne, name: "Vendor Bridal", description: "Basic", price: "9000.00", items: [{ service_template_id: serviceOne, quantity: 2 }] },
  ],
};
function request(extra: Record<string, unknown> = {}) {
  return new Request("http://localhost/templates", { method: "POST", body: JSON.stringify({
    token: extra.token, salon_jwt: "caller-jwt", salon_id: salon, ...extra,
  }) });
}
async function fixture(callerRole = "owner") {
  const pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey));
  const connection: SalonConnection = { url: "http://salon", restUrl: "http://salon/rest/v1", anonKey: "anon", encryptedServiceRoleKey: "encrypted" };
  let reads = 0;
  const vendor: TemplatesVendor = { master: () => { reads++; return Promise.resolve(structuredClone(master)); } };
  const caller: StaffCaller = { id: ownerStaff, role: callerRole, isActive: true, authUserId: "caller-auth" };
  const central: Pick<StaffLoginCentral, "connection"> = { connection: () => Promise.resolve(connection) };
  const deps = {
    central,
    admin: () => ({ caller: () => Promise.resolve(caller) } as Pick<StaffLoginAdmin, "caller">),
    vendor, decrypt: () => Promise.resolve("service-key"), secretsKey,
    publicKeysByKid: { "templates-test": publicKey }, clock: () => new Date("2026-11-25T12:00:00Z"),
  };
  return { deps, reads: () => reads, token: await signLicenseToken(payload, pair.privateKey), sign: (value: LicensePayload) => signLicenseToken(value, pair.privateKey) };
}

Deno.test("ADM-11 D15 SEC-01 owner and manager receive the vendor master with the admin import contract", async () => {
  for (const role of ["owner", "manager"]) {
    const f = await fixture(role);
    const response = await templates(request({ token: f.token }), f.deps);
    assert(response.status === 200 && response.headers.get("cache-control") === "no-store", `${role}: HTTP ${response.status}`);
    const body = await response.json();
    assert(body.import_rule.source === "admin" && body.import_rule.id_field === "admin_template_id" && body.import_rule.mode === "add_missing" && body.import_rule.never_overwrite_local_prices === true);
    assert(JSON.stringify(body.categories) === JSON.stringify(["Hair", "Skin"]));
    assert(body.services.length === 2 && body.services[0].admin_template_id === serviceOne && body.services[0].default_price === "700.00" && body.services[1].duration_minutes === null);
    assert(body.packages.length === 1 && body.packages[0].admin_template_id === packageOne && body.packages[0].items[0].quantity === 2 && body.packages[0].items[0].service_template_id === serviceOne);
    const text = JSON.stringify(body);
    for (const forbidden of [f.token, "caller-jwt", "service-key", "encrypted"]) assert(!text.includes(forbidden));
  }
});

Deno.test("ADM-11 SEC-02 SEC-07 denied callers refuse identically and the vendor list is never read", async () => {
  type Fixture = Awaited<ReturnType<typeof fixture>>;
  const adminWith = (caller: StaffCaller | null) => ({ caller: () => Promise.resolve(caller) } as Pick<StaffLoginAdmin, "caller">);
  const refuse = async (prepare: (f: Fixture) => string | Promise<string>, status: number, code: string) => {
    const f = await fixture();
    const response = await templates(request({ token: await prepare(f) }), f.deps);
    assert(response.status === status && await response.text() === `{"error":"${code}"}`, `HTTP ${response.status}`);
    assert(f.reads() === 0, "vendor master must not be read for a refused caller");
  };
  await refuse((f) => { f.deps.admin = () => adminWith({ id: ownerStaff, role: "helper", isActive: true, authUserId: "caller-auth" }); return f.token; }, 403, "forbidden");
  await refuse((f) => { f.deps.admin = () => adminWith(null); return f.token; }, 401, "unauthorized");
  await refuse((f) => { f.deps.central.connection = () => Promise.resolve(null); return f.token; }, 401, "unauthorized");
  await refuse((f) => f.token.slice(0, -1) + (f.token.endsWith("A") ? "B" : "A"), 401, "unauthorized");
  await refuse((f) => f.sign({ ...payload, issued_at: "2026-10-25T00:00:00Z", valid_until: "2026-11-08T00:00:00Z" }), 401, "unauthorized");
  await refuse((f) => f.sign({ ...payload, suspended: true }), 403, "forbidden");
  await refuse((f) => f.sign({ ...payload, paid_until: "2026-11-01T00:00:00Z", read_only_after: "2026-11-25T11:00:00Z", lock_after: "2026-11-26T00:00:00Z" }), 403, "forbidden");
  const wrongSalon = await fixture();
  const cross = await templates(request({ token: wrongSalon.token, salon_id: crypto.randomUUID() }), wrongSalon.deps);
  assert(cross.status === 403 && await cross.text() === '{"error":"forbidden"}' && wrongSalon.reads() === 0);
});

Deno.test("ADM-11 SEC-01 bounded input rejects wrong method malformed values and extra fields", async () => {
  const f = await fixture();
  for (const request_ of [
    new Request("http://localhost/templates", { method: "GET" }),
    request({ token: f.token, extra: "field" }),
    request({ token: f.token, salon_id: "not-a-uuid" }),
    request({ token: f.token, salon_jwt: "x".repeat(17000) }),
    request({ token: f.token, salon_jwt: "" }),
  ]) {
    const response = await templates(request_, f.deps);
    assert(response.status === 400 && await response.text() === '{"error":"invalid_request"}');
  }
  assert(f.reads() === 0);
});

Deno.test("ADM-11 D15 SEC-02 real harness returns only active vendor rows and no salon business data", async () => {
  const jwt = await serviceJwt(), pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey));
  const encrypted = await encryptSalonSecret(jwt, secretsKey, salon);
  const inactiveService = "cccccccc-0000-0000-0000-0000000000a3", inactivePackage = "cccccccc-0000-0000-0000-0000000000b2";
  const cleanup = `delete from public.service_templates where id in ('${serviceOne}','${serviceTwo}','${inactiveService}','${longService}'); delete from public.package_templates where id in ('${packageOne}','${inactivePackage}','${brokenPackage}'); delete from public.error_logs where device_id='${device}'; delete from public.salons where id='${salon}';`;
  await psql(cleanup);
  try {
    await psql(`insert into public.salons(id,code,name,display_name,supabase_url,supabase_anon_key,status) values('${salon}','templates-test','Test','Test','http://127.0.0.1:3001','test-public-anon','active'); insert into public.devices(id,salon_id,name,machine_fingerprint) values('${device}','${salon}','Test PC','${"f".repeat(64)}'); insert into public.salon_secrets(salon_id,service_role_key_encrypted) values('${salon}','${encrypted}');`);
    await psql(`insert into public.service_templates(id,category,name,default_price,duration_minutes,sort_order,is_active) values('${serviceOne}','Hair','Vendor Haircut',700.00,30,1,true),('${serviceTwo}','Skin','Vendor Facial',2000.00,null,0,true),('${inactiveService}','Hair','Vendor Retired',100.00,10,2,false),('${longService}','Hair',repeat('x',101),100.00,10,2,true);`);
    await psql(`insert into public.package_templates(id,name,description,price,items,is_active) values('${packageOne}','Vendor Bridal','Basic',9000.00,'[{"service_template_id":"${serviceOne}","quantity":2}]'::jsonb,true),('${inactivePackage}','Vendor Retired Pkg',null,500.00,'[]'::jsonb,false),('${brokenPackage}','Broken Package',null,100.00,'[{"service_template_id":"${serviceOne}","quantity":"2"}]'::jsonb,true);`);
    const deps = {
      central: new PostgRestStaffLoginCentral("http://127.0.0.1:3000", jwt, fetch, ""),
      admin: (connection: SalonConnection, key: string) => new PostgRestStaffLoginAdmin(connection, key),
      vendor: new PostgRestTemplatesVendor("http://127.0.0.1:3000", jwt),
      secretsKey, publicKeysByKid: { "templates-test": publicKey }, clock: () => new Date("2026-11-25T12:00:00Z"), decrypt: decryptSalonSecret,
    };
    const token = await signLicenseToken(payload, pair.privateKey);
    const ownerJwt = await serviceJwt("11111111-0000-0000-0000-000000000001", "authenticated");
    const managerJwt = await serviceJwt("11111111-0000-0000-0000-000000000002", "authenticated");
    const helperJwt = await serviceJwt("11111111-0000-0000-0000-000000000004", "authenticated");
    for (const callerJwt of [ownerJwt, managerJwt]) {
      const response = await templates(request({ token, salon_jwt: callerJwt }), deps);
      assert(response.status === 200, `real caller: HTTP ${response.status}`);
      const body = await response.json();
      assert(JSON.stringify(body.categories) === JSON.stringify(["Hair", "Skin"]));
      assert(body.services.length === 2 && body.services.every((row: { admin_template_id: string }) => row.admin_template_id !== inactiveService));
      assert(body.packages.length === 1 && body.packages[0].admin_template_id === packageOne && body.packages[0].items.length === 1);
      assert(body.dropped_rows?.services === 1 && body.dropped_rows?.packages === 1, "R4S-11 malformed rows were not counted/dropped");
      assert(body.services.find((row: { admin_template_id: string }) => row.admin_template_id === serviceOne).default_price === "700");
      const text = JSON.stringify(body);
      for (const forbidden of ["Imran Qureshi", "Nadia Butt", "Salman Mir", "Ayesha Khan", "03211234567", "Hair Color", inactiveService, inactivePackage]) assert(!text.includes(forbidden));
    }
    assert((await templates(request({ token, salon_jwt: helperJwt }), deps)).status === 403);
    assert((await templates(request({ token, salon_jwt: ownerJwt + "forged" }), deps)).status === 401);
    assert((await templates(request({ token, salon_jwt: ownerJwt, salon_id: crypto.randomUUID() }), deps)).status === 403);
  } finally { await psql(cleanup); }
});
