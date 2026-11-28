export function assert(value: unknown, message = "assertion failed"): asserts value {
  if (!value) throw new Error(message);
}

async function checkHarnessOnline(database: "central" | "salon"): Promise<void> {
  const port = database === "central" ? 3000 : 3001;
  let detail = "unknown error";
  for (let attempt = 1; attempt <= 3; attempt++) {
    try {
      const response = await fetch(`http://127.0.0.1:${port}/`, { signal: AbortSignal.timeout(10000) });
      if (response.ok) return;
      detail = `HTTP ${response.status}`;
    } catch (error) {
      detail = error instanceof Error ? error.message : String(error);
    }
    if (attempt < 3) await new Promise((resolve) => setTimeout(resolve, 1000));
  }
  throw new Error(
    `harness not reachable: PostgREST port ${port} failed 3 connection checks (last: ${detail}); run tools/harness/setup_harness.ps1 first`,
  );
}

const harnessChecks = new Map<"central" | "salon", Promise<void>>();
function harnessOnline(database: "central" | "salon"): Promise<void> {
  let check = harnessChecks.get(database);
  if (!check) {
    check = checkHarnessOnline(database);
    harnessChecks.set(database, check);
  }
  return check.catch((error) => { harnessChecks.delete(database); throw error; });
}

export async function psql(sql: string, database: "central" | "salon" = "central"): Promise<string> {
  await harnessOnline(database);
  const executable = Deno.env.get("SALON_HARNESS_PSQL");
  assert(executable, "SALON_HARNESS_PSQL is missing: run tools/test_functions.ps1");
  const result = await new Deno.Command(executable, {
    args: ["-U", "postgres", "-h", "127.0.0.1", "-p", database === "central" ? "5432" : "5433", "-w", "-d", database, "-v", "ON_ERROR_STOP=1", "-At", "-c", sql],
    stdout: "piped", stderr: "piped",
  }).output();
  assert(result.success, `psql ${database} query failed (exit ${result.code}): ${new TextDecoder().decode(result.stderr)}`);
  return new TextDecoder().decode(result.stdout).trim();
}

const b64 = (data: Uint8Array | string) => btoa(typeof data === "string" ? data : String.fromCharCode(...data))
  .replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
export async function serviceJwt(subject?: string, role = "service_role"): Promise<string> {
  const header = b64(JSON.stringify({ alg: "HS256", typ: "JWT" }));
  const payload = b64(JSON.stringify({ role, ...(subject ? { sub: subject } : {}), exp: Math.floor(Date.now() / 1000) + 3600 }));
  const key = await crypto.subtle.importKey("raw", new TextEncoder().encode("test-jwt-secret-change-in-production"), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const signature = new Uint8Array(await crypto.subtle.sign("HMAC", key, new TextEncoder().encode(`${header}.${payload}`)));
  return `${header}.${payload}.${b64(signature)}`;
}

let centralMigrations: Promise<void> | null = null;
export function ensureCentralMigrations(): Promise<void> {
  return centralMigrations ??= (async () => {
    await psql(await Deno.readTextFile("sql/migrations/000_schema_migrations.sql"));
    for (const file of ["001_support_grant_singleton_central.sql", "002_activation_recovery_central.sql", "003_activation_rate_limit_central.sql", "004_activation_fingerprint_case_central.sql"]) {
      const sql = await Deno.readTextFile(`sql/migrations/${file}`);
      await psql(sql); await psql(sql);
    }
    assert(await psql("select count(*) from public.schema_migrations where version in ('001_support_grant_singleton_central','002_activation_recovery_central','003_activation_rate_limit_central','004_activation_fingerprint_case_central');") === "4");
    await psql("notify pgrst, 'reload schema';");
    const jwt = await serviceJwt();
    for (let attempt = 0; attempt < 20; attempt++) {
      const root = await fetch("http://127.0.0.1:3000/", { headers: { authorization: `Bearer ${jwt}`, apikey: jwt } });
      const schema = await root.text();
      if (schema.includes("create_support_grant_singleton") && schema.includes("prepare_activation_code") && schema.includes("redeem_activation_code_v2") && schema.includes("reserve_activation_failure")) return;
      await new Promise((resolve) => setTimeout(resolve, 250));
    }
    throw new Error("central migration RPCs were not loaded by PostgREST");
  })();
}
export const ensureSupportGrantMigration = ensureCentralMigrations;
