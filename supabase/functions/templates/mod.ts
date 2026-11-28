import { errorResponse, jsonResponse } from "../shared/http.ts";
import { verifyLicenseToken } from "../shared/license_token.ts";
import { type SalonConnection, type StaffLoginAdmin, type StaffLoginCentral } from "../create-staff-login/mod.ts";

// D15: read-only vendor master. The response contract tells the client how to import:
// add-missing rows with source='admin' and admin_template_id; local rows (matched by
// admin_template_id) are never updated, so owner price edits can never be overwritten.
export const importRule = { source: "admin", id_field: "admin_template_id", mode: "add_missing", never_overwrite_local_prices: true } as const;
export type VendorServiceRow = { admin_template_id: string; category: string; name: string; default_price: string; duration_minutes: number | null; sort_order: number };
export type VendorPackageItem = { service_template_id: string; quantity: number };
export type VendorPackageRow = { admin_template_id: string; name: string; description: string | null; price: string; items: VendorPackageItem[] };
export type VendorMaster = { categories: string[]; services: VendorServiceRow[]; packages: VendorPackageRow[]; dropped_rows: { services: number; packages: number } };
export interface TemplatesVendor {
  master(): Promise<VendorMaster>;
}
export type TemplatesDeps = {
  central: Pick<StaffLoginCentral, "connection">;
  admin: (connection: SalonConnection, serviceRoleKey: string) => Pick<StaffLoginAdmin, "caller">;
  vendor: TemplatesVendor;
  decrypt: (envelope: string, key: string, salonId: string) => Promise<string>;
  secretsKey: string;
  publicKeysByKid: Readonly<Record<string, Uint8Array>>;
  clock: () => Date;
};
type Input = { token: string; salonJwt: string; salonId: string };
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const fields = ["token", "salon_jwt", "salon_id"];
function input(value: unknown): Input {
  if (!value || typeof value !== "object" || Array.isArray(value)) throw new Error("Invalid request");
  const row = value as Record<string, unknown>;
  if (Object.keys(row).length !== fields.length || !fields.every((key) => Object.hasOwn(row, key)) ||
    typeof row.token !== "string" || !row.token || row.token.length > 16384 ||
    typeof row.salon_jwt !== "string" || !row.salon_jwt || row.salon_jwt.length > 16384 ||
    typeof row.salon_id !== "string" || !uuid.test(row.salon_id)) throw new Error("Invalid request");
  return { token: row.token, salonJwt: row.salon_jwt, salonId: row.salon_id };
}
function serviceRow(row: Record<string, unknown>): VendorServiceRow | null {
  if (typeof row.id !== "string" || !uuid.test(row.id) ||
    typeof row.category !== "string" || !row.category || row.category.length > 100 ||
    typeof row.name !== "string" || !row.name || row.name.length > 100 ||
    typeof row.default_price !== "number" || !Number.isFinite(row.default_price) || row.default_price < 0 || row.default_price > 1e10 ||
    (row.duration_minutes !== null && !(Number.isInteger(row.duration_minutes) && (row.duration_minutes as number) > 0)) ||
    !Number.isInteger(row.sort_order)) return null;
  return { admin_template_id: row.id, category: row.category, name: row.name, default_price: String(row.default_price), duration_minutes: row.duration_minutes as number | null, sort_order: row.sort_order as number };
}
function itemRow(value: unknown): VendorPackageItem | null {
  if (!value || typeof value !== "object" || Array.isArray(value)) return null;
  const row = value as Record<string, unknown>;
  if (typeof row.service_template_id !== "string" || !uuid.test(row.service_template_id) ||
    typeof row.quantity !== "number" || !Number.isFinite(row.quantity) || row.quantity <= 0 || row.quantity > 1e6) return null;
  return { service_template_id: row.service_template_id, quantity: row.quantity };
}
function packageRow(row: Record<string, unknown>): VendorPackageRow | null {
  if (typeof row.id !== "string" || !uuid.test(row.id) ||
    typeof row.name !== "string" || !row.name || row.name.length > 100 ||
    (row.description !== null && (typeof row.description !== "string" || row.description.length > 500)) ||
    typeof row.price !== "number" || !Number.isFinite(row.price) || row.price < 0 || row.price > 1e10 ||
    !Array.isArray(row.items)) return null;
  const items = row.items.map(itemRow);
  if (items.some((item) => item === null)) return null;
  return { admin_template_id: row.id, name: row.name, description: row.description as string | null, price: String(row.price), items: items as VendorPackageItem[] };
}
export async function templates(request: Request, deps: TemplatesDeps): Promise<Response> {
  let body: Input;
  try { if (request.method !== "POST") throw new Error("Invalid request"); body = input(await request.json()); }
  catch { return errorResponse("invalid_request", 400); }
  try {
    const token = await verifyLicenseToken(body.token, deps.publicKeysByKid, deps.clock()).catch(() => null);
    if (!token) return errorResponse("unauthorized", 401);
    if (token.suspended || Date.parse(token.read_only_after) <= deps.clock().getTime()) return errorResponse("forbidden", 403);
    if (token.salon !== body.salonId) return errorResponse("forbidden", 403);
    const connection = await deps.central.connection(token.salon, token.device);
    if (!connection) return errorResponse("unauthorized", 401);
    const serviceRoleKey = await deps.decrypt(connection.encryptedServiceRoleKey, deps.secretsKey, token.salon);
    const caller = await deps.admin(connection, serviceRoleKey).caller(body.salonJwt);
    if (!caller || !caller.isActive || !caller.authUserId) return errorResponse("unauthorized", 401);
    if (!["owner", "manager"].includes(caller.role)) return errorResponse("forbidden", 403);
    const master = await deps.vendor.master();
    return jsonResponse({ import_rule: importRule, ...master });
  } catch { return errorResponse("internal_error", 500); }
}

export class PostgRestTemplatesVendor implements TemplatesVendor {
  constructor(private readonly baseUrl: string, private readonly serviceRoleKey: string, private readonly fetcher: typeof fetch = fetch) {}
  private async rows(path: string): Promise<Record<string, unknown>[]> {
    const response = await this.fetcher(`${this.baseUrl.replace(/\/$/, "")}${path}`, { headers: { authorization: `Bearer ${this.serviceRoleKey}`, apikey: this.serviceRoleKey } });
    const body = response.ok ? await response.json().catch(() => null) : null;
    if (!response.ok || !Array.isArray(body) || body.length > 5000) throw new Error("Vendor master read failed");
    return body;
  }
  async master(): Promise<VendorMaster> {
    const [services, packages] = await Promise.all([
      this.rows("/service_templates?is_active=eq.true&select=id,category,name,default_price,duration_minutes,sort_order&order=category.asc,name.asc"),
      this.rows("/package_templates?is_active=eq.true&select=id,name,description,price,items&order=name.asc"),
    ]);
    const parsedServices = services.map(serviceRow).filter((row) => row !== null);
    const parsedPackages = packages.map(packageRow).filter((row) => row !== null);
    return { categories: [...new Set(parsedServices.map((row) => row.category))].sort(), services: parsedServices, packages: parsedPackages,
      dropped_rows: { services: services.length - parsedServices.length, packages: packages.length - parsedPackages.length } };
  }
}
