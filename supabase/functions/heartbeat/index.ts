import { heartbeat, PostgRestHeartbeatDb } from "./mod.ts";
import { signLicenseToken } from "../shared/license_token.ts";

function required(name: string): string {
  const value = Deno.env.get(name);
  if (!value) throw new Error(`Missing environment variable: ${name}`);
  return value;
}
function bytes(value: string): Uint8Array<ArrayBuffer> {
  const padded = value.replaceAll("-", "+").replaceAll("_", "/") + "=".repeat((4 - value.length % 4) % 4);
  return Uint8Array.from(atob(padded), (character) => character.charCodeAt(0));
}
const privateKey = await crypto.subtle.importKey("pkcs8", bytes(required("LICENSE_PRIVATE_KEY_PKCS8")), "Ed25519", false, ["sign"]);
const publicKeysByKid = Object.fromEntries(Object.entries(JSON.parse(required("LICENSE_PUBLIC_KEYS_JSON")) as Record<string, string>)
  .map(([kid, key]) => [kid, bytes(key)]));
const db = new PostgRestHeartbeatDb(required("CENTRAL_SUPABASE_URL"), required("CENTRAL_SUPABASE_SERVICE_ROLE_KEY"));
Deno.serve((request) => heartbeat(request, {
  db, clock: () => new Date(), publicKeysByKid, kid: required("LICENSE_KEY_ID"),
  sign: (payload) => signLicenseToken(payload, privateKey),
}));
