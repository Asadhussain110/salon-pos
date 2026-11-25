export function assert(value: unknown, message = "assertion failed"): asserts value {
  if (!value) throw new Error(message);
}

export async function psql(sql: string, database: "central" | "salon" = "central"): Promise<string> {
  try {
    const response = await fetch(`http://127.0.0.1:${database === "central" ? 3000 : 3001}/`, { signal: AbortSignal.timeout(10000) });
    if (!response.ok) throw new Error(`${database} PostgREST is unavailable`);
  } catch { throw new Error("harness not running: run tools/harness/setup_harness.ps1 first"); }
  const executable = Deno.env.get("SALON_HARNESS_PSQL");
  assert(executable, "SALON_HARNESS_PSQL is missing: run tools/test_functions.ps1");
  const result = await new Deno.Command(executable, {
    args: ["-U", "postgres", "-h", "127.0.0.1", "-p", database === "central" ? "5432" : "5433", "-w", "-d", database, "-v", "ON_ERROR_STOP=1", "-At", "-c", sql],
    stdout: "piped", stderr: "piped",
  }).output();
  assert(result.success, new TextDecoder().decode(result.stderr));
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
