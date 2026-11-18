// hello.ts — slice 0 hello-world Edge Function (toolchain check only).
// Real functions (activate, heartbeat, templates, create-staff-login,
// support-grant) are built in later slices.

Deno.serve((_req: Request): Response => {
  return new Response(JSON.stringify({ ok: true, function: "hello" }), {
    headers: { "Content-Type": "application/json" },
  });
});
