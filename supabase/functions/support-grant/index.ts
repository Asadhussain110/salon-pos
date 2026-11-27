import { supportGrant, PostgRestSupportGrantStore } from "./mod.ts";
import { PostgRestStaffLoginAdmin, PostgRestStaffLoginCentral } from "../create-staff-login/mod.ts";
import { decryptSalonSecret } from "../shared/salon_secrets.ts";

function required(name: string): string {
  const value = Deno.env.get(name);
  if (!value) throw new Error(`Missing environment variable: ${name}`);
  return value;
}
function bytes(value: string): Uint8Array<ArrayBuffer> {
  const padded = value.replaceAll("-", "+").replaceAll("_", "/") + "=".repeat((4 - value.length % 4) % 4);
  return Uint8Array.from(atob(padded), (character) => character.charCodeAt(0));
}
const publicKeysByKid = Object.fromEntries(Object.entries(JSON.parse(required("LICENSE_PUBLIC_KEYS_JSON")) as Record<string, string>)
  .map(([kid, key]) => [kid, bytes(key)]));
const centralUrl = required("CENTRAL_SUPABASE_URL"), centralKey = required("CENTRAL_SUPABASE_SERVICE_ROLE_KEY");
const central = new PostgRestStaffLoginCentral(centralUrl, centralKey), grants = new PostgRestSupportGrantStore(centralUrl, centralKey);
const secretsKey = required("SALON_SECRETS_KEY");
Deno.serve((request) => supportGrant(request, { central, grants, secretsKey, publicKeysByKid, clock: () => new Date(), decrypt: decryptSalonSecret,
  admin: (connection, serviceRoleKey) => new PostgRestStaffLoginAdmin(connection, serviceRoleKey),
}));
