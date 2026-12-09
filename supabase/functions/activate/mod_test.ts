import { activate, ActivationError, PostgRestActivationDb, type ActivationConfig, type ActivationDatabase } from "./mod.ts";
import { type ActivationErrorLogs, hashActivationIp } from "../shared/activation_rate_limit.ts";
import { type LicensePayload, signLicenseToken, verifyLicenseToken } from "../shared/license_token.ts";
import { psql, serviceJwt, ensureCentralMigrations } from "../shared/harness_test.ts";

function assert(value: unknown, message = "assertion failed"): asserts value { if (!value) throw new Error(message); }
const now = () => new Date("2026-11-25T00:00:00Z");
const config: ActivationConfig = {
  salonUrl: "http://127.0.0.1:3001", anonKey: "test-public-anon", displayName: "Test Salon", logoUrl: null,
  plan: "pro", features: { barcode: true }, paidUntil: "2027-01-01T00:00:00Z",
  readOnlyAfter: "2027-01-08T00:00:00Z", lockAfter: "2027-01-15T00:00:00Z", suspended: false,
};
const request = (code = "ABCDE-12345", ip = "203.0.113.10", fingerprint = "f".repeat(64), deviceName = "Front PC") => new Request("http://localhost/activate", {
  method: "POST", headers: { "content-type": "application/json", "x-forwarded-for": ip },
  body: JSON.stringify({ code, device_name: deviceName, machine_fingerprint_hash: fingerprint, platform: "windows" }),
});
function fixture(kind: ActivationError["kind"] = "invalid_code", alwaysFail = false) {
  const rows: { level: "warning" | "error"; message: string }[] = [];
  const logs: ActivationErrorLogs = {
    count: (message) => Promise.resolve(rows.filter((row) => row.message === message).length),
    insert: (row) => { rows.push(row); return Promise.resolve(); },
  };
  let redemptions = 0, usedCode: string | null = null, usedDevice: string | null = null;
  const salonId = "11111111-1111-1111-1111-111111111111";
  const db: ActivationDatabase = {
    prepare: ({ code }) => {
      if (alwaysFail || kind === "device_limit" || (usedCode !== null && usedCode !== code)) return Promise.reject(new ActivationError(kind));
      return Promise.resolve({ salonId, deviceId: usedDevice });
    },
    redeem: (input) => {
      redemptions++;
      if (alwaysFail || kind === "device_limit" || (usedCode !== null && usedCode !== input.code)) return Promise.reject(new ActivationError(kind));
      usedCode = input.code; usedDevice = input.deviceId;
      return Promise.resolve({ salonId, deviceId: input.deviceId });
    },
    config: () => Promise.resolve(config),
  };
  return { rows, logs, db, redemptions: () => redemptions };
}
async function signer() {
  const pair = await crypto.subtle.generateKey("Ed25519", true, ["sign", "verify"]) as CryptoKeyPair;
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey));
  return { publicKey, sign: (payload: LicensePayload) => signLicenseToken(payload, pair.privateKey) };
}
async function realActivationFixture(codes: string[], ip: string) {
  await ensureCentralMigrations();
  const salon = crypto.randomUUID(), failureMessage = `activation_failed ip_sha256=${await hashActivationIp(ip)}`;
  const mappedFailureMessage = `activation_failed ip_sha256=${await hashActivationIp(`::ffff:${ip}`)}`;
  const cleanup = `delete from public.error_logs where message in ('${failureMessage}','${mappedFailureMessage}'); delete from public.salons where id='${salon}';`;
  await psql(cleanup);
  const values = codes.map((code) => `('${salon}',encode(extensions.digest('${code}','sha256'),'hex'),now()+interval '72 hours')`).join(",");
  await psql(`insert into public.salons(id,code,name,display_name,supabase_url,supabase_anon_key,status) values('${salon}','r4s-${salon.slice(0,8)}','R4S','R4S Salon','http://127.0.0.1:3001','test-public-anon','active'); insert into public.licenses(salon_id,plan_id,paid_until,max_devices) select '${salon}',id,'2027-01-01T00:00:00Z',1 from public.plans where code='basic'; insert into public.activation_codes(salon_id,code_hash,expires_at) values ${values};`);
  const db = new PostgRestActivationDb("http://127.0.0.1:3000", await serviceJwt());
  return { salon, db, cleanup, deps: (sign: (payload: LicensePayload) => Promise<string>) => ({ db, logs: db, clock: () => new Date(), kid: "test-key", sign }) };
}
const codeState = (salon: string, code: string) => psql(`select used_at is null from public.activation_codes where salon_id='${salon}' and code_hash=encode(extensions.digest('${code}','sha256'),'hex');`);

Deno.test("LIC-01 LIC-02 activate returns config and a handler-signed token without secrets", async () => {
  const f = fixture(), sign = await signer();
  const response = await activate(request(), { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign });
  assert(response.status === 200 && response.headers.get("cache-control") === "no-store");
  const body = await response.json();
  assert(body.salon_url === config.salonUrl && body.anon_key === config.anonKey && body.device_id);
  assert(body.branding.display_name === "Test Salon" && body.features.barcode === true);
  const payload = await verifyLicenseToken(body.token, { "test-key": sign.publicKey }, now());
  assert(payload.device === body.device_id && payload.salon === body.salon_id && payload.plan === "pro" && payload.valid_until === "2026-12-09T00:00:00.000Z");
  const serialized = JSON.stringify(body);
  assert(!serialized.includes("service_role") && !serialized.includes("db_password") && !serialized.includes("f".repeat(64)));
});

Deno.test("LIC-01 LIC-10 failures are generic except device limit and never log activation inputs", async () => {
  const f = fixture(), sign = await signer();
  await activate(request(), { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign });
  const shapes: string[] = [];
  for (const code of ["USED-12345", "EXPIRED-12345", "REVOKED-12345", "UNKNOWN-12345"]) {
    const response = await activate(request(code), { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign });
    shapes.push(await response.text());
    assert(response.status === 400);
  }
  assert(shapes.every((shape) => shape === '{"error":"invalid_code"}'));
  const limited = fixture("device_limit");
  const response = await activate(request(), { db: limited.db, logs: limited.logs, clock: now, kid: "test-key", sign: sign.sign });
  assert(response.status === 403 && (await response.text()).includes("Device limit reached for this plan"));
  const logs = JSON.stringify([...f.rows, ...limited.rows]);
  assert(!logs.includes("203.0.113.10") && !logs.includes("12345") && !logs.includes("f".repeat(64)));
});

Deno.test("SEC-09 eleventh failed activation is 429 before the code table is touched", async () => {
  const f = fixture("invalid_code", true), sign = await signer();
  const deps = { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign };
  let last = new Response();
  for (let attempt = 1; attempt <= 10; attempt++) { last = await activate(request(`BAD-${attempt}`), deps); assert(last.status === 400); }
  const calls = f.redemptions();
  const blocked = await activate(request("ELEVENTH"), deps);
  assert(blocked.status === 429 && await blocked.text() === '{"error":"rate_limited"}');
  const forwarded = await activate(new Request(request("TWELFTH"), { headers: { "content-type": "application/json", "x-forwarded-for": "192.0.2.1, 203.0.113.10" } }), deps);
  assert(forwarded.status === 429, "rightmost proxy-appended XFF entry was not used");
  assert(f.rows.length === 10 && f.redemptions() === calls);
});

Deno.test("SEC-01 activation transport and configuration failures return fixed safe errors", async () => {
  const f = fixture("invalid_code", true), sign = await signer();
  const deps = { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign };
  const put = await activate(new Request(request(), { method: "PUT" }), deps);
  assert(put.status === 400 && f.redemptions() === 0);
  f.logs.insert = () => Promise.reject(new Error("test-only logging detail"));
  const logging = await activate(request(), deps);
  assert(logging.status === 500 && await logging.text() === '{"error":"internal_error"}');
  const missing = fixture();
  missing.db.config = () => Promise.resolve({ ...config, anonKey: "" });
  const response = await activate(request(), { ...deps, db: missing.db, logs: missing.logs });
  assert(response.status === 500 && await response.text() === '{"error":"internal_error"}');
  const hostile = fixture();
  const rejectedName = await activate(request("HOSTILE-NAME", "203.0.113.10", "f".repeat(64), '<img src=x onerror=alert(1)>\nsecond line'), { ...deps, db: hostile.db, logs: hostile.logs });
  assert(rejectedName.status === 400 && await rejectedName.text() === '{"error":"invalid_code"}' && hostile.redemptions() === 0, "R4S-12 hostile device name reached redemption");
});

Deno.test("SEC-09 R4S-10 limiter infrastructure failure is 500 with a count-only error", async () => {
  const f = fixture(), sign = await signer();
  f.logs.count = () => Promise.reject(new Error("test-only count-store outage"));
  const response = await activate(request(), { db: f.db, logs: f.logs, clock: now, kid: "test-key", sign: sign.sign });
  assert(response.status === 500 && await response.text() === '{"error":"internal_error"}' && f.redemptions() === 0);
  assert(f.rows.some((row) => row.level === "error" && row.message === "activation_rate_limit_error count=1"));
  const reservation = fixture("invalid_code", true);
  reservation.logs.reserve = () => Promise.reject(new Error("test-only reservation outage"));
  const reserveFailed = await activate(request(), { db: reservation.db, logs: reservation.logs, clock: now, kid: "test-key", sign: sign.sign });
  assert(reserveFailed.status === 500 && await reserveFailed.text() === '{"error":"internal_error"}');
  assert(reservation.rows.some((row) => row.level === "error" && row.message === "activation_rate_limit_error count=1"));
});

Deno.test("SEC-09 R4S-3 twenty parallel failures reserve exactly ten hourly attempts", async () => {
  const ip = "203.0.113.84", f = await realActivationFixture(["PARALLEL-VALID"], ip), sign = await signer();
  try {
    const responses = await Promise.all(Array.from({ length: 20 }, (_, i) => activate(request(`PARALLEL-BAD-${i}`, ip), f.deps(sign.sign))));
    assert(responses.filter((response) => response.status === 400).length === 10, responses.map((response) => response.status).join(","));
    assert(responses.filter((response) => response.status === 429).length === 10);
    assert((await psql(`select count(*) from public.error_logs where message='activation_failed ip_sha256=${await hashActivationIp(ip)}';`)) === "10");
    const authenticated = await serviceJwt(undefined, "authenticated");
    const denied = await fetch("http://127.0.0.1:3000/rpc/reserve_activation_failure", { method: "POST", headers: { authorization: `Bearer ${authenticated}`, apikey: authenticated, "content-type": "application/json" }, body: JSON.stringify({ p_message: `activation_failed ip_sha256=${await hashActivationIp(ip)}`, p_since: new Date(Date.now() - 3600000).toISOString(), p_limit: 10 }) });
    await denied.text();
    assert([401, 403].includes(denied.status), `authenticated reserve RPC HTTP ${denied.status}`);
  } finally { await psql(f.cleanup); }
});

Deno.test("SEC-09 R4S-4 IPv4 and IPv4-mapped IPv6 share one real hourly bucket", async () => {
  const ip = "203.0.113.85", f = await realActivationFixture(["MAPPED-VALID"], ip), sign = await signer();
  try {
    for (let i = 0; i < 10; i++) assert((await activate(request(`MAPPED-BAD-${i}`, ip), f.deps(sign.sign))).status === 400);
    const mapped = await activate(request("MAPPED-BAD-11", `::ffff:${ip}`), f.deps(sign.sign));
    assert(mapped.status === 429 && await mapped.text() === '{"error":"rate_limited"}');
    assert((await psql(`select count(*) from public.error_logs where message like 'activation_failed ip_sha256=%' and message in ('activation_failed ip_sha256=${await hashActivationIp(ip)}','activation_failed ip_sha256=${await hashActivationIp(`::ffff:${ip}`)}');`)) === "10");
  } finally { await psql(f.cleanup); }
});

Deno.test("LIC-01 LIC-02 SEC-09 real PostgREST redeems once verifies token and limits failures", async () => {
  await ensureCentralMigrations();
  const salon = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa", ip = "203.0.113.77";
  const failureMessage = `activation_failed ip_sha256=${await hashActivationIp(ip)}`;
  const cleanup = `delete from public.error_logs where message='${failureMessage}'; delete from public.salons where id='${salon}';`;
  await psql(cleanup);
  try {
    await psql(`insert into public.salons(id,code,name,display_name,supabase_url,supabase_anon_key,status) values('${salon}','activate-test','Activate Test','Handler Salon','http://127.0.0.1:3001','test-public-anon','active'); insert into public.licenses(salon_id,plan_id,paid_until,features) select '${salon}',id,'2027-01-01T00:00:00Z','{"inventory":true}' from public.plans where code='basic'; insert into public.activation_codes(salon_id,code_hash,expires_at) values('${salon}',encode(extensions.digest('ABCDE-12345','sha256'),'hex'),now()+interval '72 hours'),('${salon}',encode(extensions.digest('EXPIRE-12345','sha256'),'hex'),now()-interval '1 hour'); insert into public.error_logs(level,message,created_at) values('warning','${failureMessage}',now()-interval '2 hours');`);
    const jwt = await serviceJwt(), db = new PostgRestActivationDb("http://127.0.0.1:3000", jwt), sign = await signer();
    assert(await db.count(failureMessage, new Date(Date.now() - 3600000).toISOString()) === 0);
    const deps = { db, logs: db, clock: () => new Date(), kid: "test-key", sign: sign.sign };
    const response = await activate(request("ABCDE-12345", ip, "F".repeat(64)), deps);
    assert(response.status === 200);
    const body = await response.json(), device = body.device_id as string;
    const payload = await verifyLicenseToken(body.token, { "test-key": sign.publicKey }, new Date());
    assert(payload.salon === salon && payload.device === device && body.branding.display_name === "Handler Salon");
    const rows = await (await fetch(`http://127.0.0.1:3000/devices?id=eq.${device}&select=id,salon_id,name,machine_fingerprint`, { headers: { authorization: `Bearer ${jwt}`, apikey: jwt } })).json();
    assert(rows.length === 1 && rows[0].salon_id === salon && rows[0].machine_fingerprint === "f".repeat(64));
    await psql(`update public.licenses set max_devices=1 where salon_id='${salon}'; insert into public.activation_codes(salon_id,code_hash,expires_at) values('${salon}',encode(extensions.digest('LIMIT-12345','sha256'),'hex'),now()+interval '72 hours');`);
    const limited = await activate(request("LIMIT-12345", ip, "e".repeat(64)), deps);
    assert(limited.status === 403 && (await limited.text()).includes("Device limit reached for this plan"));
    assert((await psql(`select used_at is null from public.activation_codes where salon_id='${salon}' and code_hash=encode(extensions.digest('LIMIT-12345','sha256'),'hex');`)) === "t");
    await psql(`update public.devices set is_revoked=true,revoked_at=now() where id='${device}';`);
    assert((await activate(request("ABCDE-12345", ip), deps)).status === 400);
    assert((await psql(`select is_revoked from public.devices where id='${device}';`)) === "t");
    assert((await activate(request("EXPIRE-12345", ip), deps)).status === 400);
    for (let attempt = 4; attempt <= 10; attempt++) assert((await activate(request(`UNKNOWN-${attempt}`, ip), deps)).status === 400);
    assert((await activate(request("UNKNOWN-11", ip), deps)).status === 429);
    assert((await psql(`select count(*) from public.error_logs where message='${failureMessage}' and created_at>=now()-interval '1 hour';`)) === "10");
  } finally { await psql(cleanup); }
});

Deno.test("LIC-01 LIC-02 R4S-1 signing failure leaves code retryable and lost response recovers one device", async () => {
  const ip = "203.0.113.81", code = "SIGN-FAIL", fingerprint = "a".repeat(64), f = await realActivationFixture([code], ip), sign = await signer();
  try {
    const failed = await activate(request(code, ip, fingerprint), { ...f.deps(sign.sign), sign: () => Promise.reject(new Error("test-only signing failure")) });
    assert(failed.status === 500 && await failed.text() === '{"error":"internal_error"}');
    assert(await codeState(f.salon, code) === "t", "signing failure consumed the activation code");
    const retried = await activate(request(code, ip, fingerprint), f.deps(sign.sign));
    const retriedText = await retried.text();
    assert(retried.status === 200, `retry after signing failure: ${retried.status} ${retriedText}`);
    const first = JSON.parse(retriedText);
    await new Promise((resolve) => setTimeout(resolve, 5));
    const recovered = await activate(request(code, ip, fingerprint), f.deps(sign.sign));
    const recoveredText = await recovered.text();
    assert(recovered.status === 200, `lost-response retry: ${recovered.status} ${recoveredText}`);
    const second = JSON.parse(recoveredText);
    assert(second.device_id === first.device_id && second.token !== first.token, "retry did not return a fresh token for the same device");
    assert((await psql(`select count(*) from public.devices where salon_id='${f.salon}';`)) === "1");
    const other = await activate(request(code, ip, "b".repeat(64)), f.deps(sign.sign));
    assert(other.status === 400 && await other.text() === '{"error":"invalid_code"}');
    assert((await psql(`select count(*) from public.devices where salon_id='${f.salon}';`)) === "1");
    const authenticated = await serviceJwt(undefined, "authenticated");
    const denied = await fetch("http://127.0.0.1:3000/rpc/prepare_activation_code", { method: "POST", headers: { authorization: `Bearer ${authenticated}`, apikey: authenticated, "content-type": "application/json" }, body: JSON.stringify({ p_code: code, p_machine_fingerprint: fingerprint }) });
    assert([401, 403].includes(denied.status), `authenticated prepare RPC HTTP ${denied.status}`);
    await psql(`update public.activation_codes set used_at=now()-interval '16 minutes' where salon_id='${f.salon}';`);
    const expiredRetry = await activate(request(code, ip, fingerprint), f.deps(sign.sign));
    assert(expiredRetry.status === 400 && await expiredRetry.text() === '{"error":"invalid_code"}');
    assert((await psql(`select count(*) from public.devices where salon_id='${f.salon}';`)) === "1");
  } finally { await psql(f.cleanup); }
});

Deno.test("LIC-10 ADM-08 R4S-6 fresh code cannot clear portal revocation", async () => {
  const ip = "203.0.113.82", code = "REVOKE-FRESH", fingerprint = "d".repeat(64), f = await realActivationFixture([code], ip), sign = await signer();
  const device = crypto.randomUUID();
  try {
    await psql(`insert into public.devices(id,salon_id,name,machine_fingerprint,platform,is_revoked,revoked_at) values('${device}','${f.salon}','Revoked PC','${fingerprint}','windows',true,'2026-11-01T00:00:00Z');`);
    const response = await activate(request(code, ip, fingerprint), f.deps(sign.sign));
    assert(response.status === 400 && await response.text() === '{"error":"invalid_code"}', "revoked fingerprint was activated");
    assert((await psql(`select is_revoked and revoked_at='2026-11-01T00:00:00Z' from public.devices where id='${device}';`)) === "t", "portal revocation changed");
    assert(await codeState(f.salon, code) === "t" && (await psql(`select count(*) from public.devices where salon_id='${f.salon}';`)) === "1");
    assert((await activate(request(code, ip, fingerprint), f.deps(sign.sign))).status === 400);
  } finally { await psql(f.cleanup); }
});

Deno.test("LIC-10 R4C-3 uppercase and case-variant revoked fingerprints cannot be bypassed", async () => {
  const ip = "203.0.113.86", code = "REVOKE-CASE", duplicateCode = "REVOKE-DUP", orderedCode = "REVOKE-ORDER", fingerprint = "c".repeat(64), f = await realActivationFixture([code, duplicateCode, orderedCode], ip), sign = await signer();
  const device = crypto.randomUUID();
  try {
    await psql(`insert into public.devices(id,salon_id,name,machine_fingerprint,platform,is_revoked,revoked_at) values('${device}','${f.salon}','Legacy Revoked PC','${fingerprint.toUpperCase()}','windows',true,'2026-11-01T00:00:00Z');`);
    let prepareRefused = false;
    try { await f.db.prepare({ code, fingerprint }); }
    catch (error) { prepareRefused = error instanceof ActivationError && error.kind === "invalid_code"; }
    assert(prepareRefused, "direct prepare bypassed the uppercase-stored revoked fingerprint");
    const response = await activate(request(code, ip, fingerprint), f.deps(sign.sign));
    assert(response.status === 400 && await response.text() === '{"error":"invalid_code"}', "uppercase-stored revoked fingerprint was bypassed");
    let directRefused = false;
    try { await f.db.redeem({ code, deviceId: crypto.randomUUID(), deviceName: "Direct PC", fingerprint, platform: "windows" }); }
    catch (error) { directRefused = error instanceof ActivationError && error.kind === "invalid_code"; }
    assert(directRefused, "direct redeem bypassed the uppercase-stored revoked fingerprint");
    assert((await psql(`select is_revoked and revoked_at='2026-11-01T00:00:00Z' from public.devices where id='${device}';`)) === "t");
    assert(await codeState(f.salon, code) === "t" && (await psql(`select count(*) from public.devices where salon_id='${f.salon}';`)) === "1");
    await psql(`insert into public.devices(id,salon_id,name,machine_fingerprint,platform) values('${crypto.randomUUID()}','${f.salon}','Active Case Variant','${fingerprint}','windows');`);
    const duplicate = await activate(request(duplicateCode, ip, fingerprint), f.deps(sign.sign));
    assert(duplicate.status === 400 && await duplicate.text() === '{"error":"invalid_code"}', "active case-variant hid a revoked fingerprint");
    assert(await codeState(f.salon, duplicateCode) === "t" && (await psql(`select count(*) from public.devices where salon_id='${f.salon}';`)) === "2");
    const orderedFingerprint = "e".repeat(64);
    await psql(`insert into public.devices(id,salon_id,name,machine_fingerprint,platform) values('${crypto.randomUUID()}','${f.salon}','Active Uppercase','${orderedFingerprint.toUpperCase()}','windows'); insert into public.devices(id,salon_id,name,machine_fingerprint,platform,is_revoked,revoked_at) values('${crypto.randomUUID()}','${f.salon}','Revoked Lowercase','${orderedFingerprint}','windows',true,'2026-11-01T00:00:00Z');`);
    const ordered = await activate(request(orderedCode, ip, orderedFingerprint), f.deps(sign.sign));
    assert(ordered.status === 400 && await ordered.text() === '{"error":"invalid_code"}', "first active row hid a later revoked case-variant");
    assert(await codeState(f.salon, orderedCode) === "t" && (await psql(`select count(*) from public.devices where salon_id='${f.salon}';`)) === "4");
  } finally { await psql(f.cleanup); }
});

Deno.test("LIC-10 R4S-5 ten parallel activations leave one active device on a one-device plan", async () => {
  const ip = "203.0.113.83", codes = Array.from({ length: 10 }, (_, i) => `RACE-${i}`), f = await realActivationFixture(codes, ip), sign = await signer();
  try {
    await psql(`create or replace function public.r4s5_activation_delay() returns trigger language plpgsql as $$ begin perform pg_sleep(0.3); return new; end; $$; drop trigger if exists r4s5_activation_delay on public.devices; create trigger r4s5_activation_delay before insert on public.devices for each row when (new.salon_id='${f.salon}') execute function public.r4s5_activation_delay();`);
    const responses = await Promise.all(codes.map((code, i) => activate(request(code, ip, i.toString(16).padStart(64, "0")), f.deps(sign.sign))));
    assert(responses.filter((response) => response.status === 200).length === 1, responses.map((response) => response.status).join(","));
    for (const response of responses) if (response.status !== 200) assert(response.status === 403 && (await response.text()).includes("Device limit reached"));
    assert((await psql(`select count(*) from public.devices where salon_id='${f.salon}' and not is_revoked;`)) === "1");
    assert((await psql(`select count(*) from public.activation_codes where salon_id='${f.salon}' and used_at is not null;`)) === "1");
  } finally { await psql(`drop trigger if exists r4s5_activation_delay on public.devices; drop function if exists public.r4s5_activation_delay();`); await psql(f.cleanup); }
});
