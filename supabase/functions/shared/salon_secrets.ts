const encoder = new TextEncoder();
const aad = encoder.encode("salon_secrets:v1");
const encode = (data: Uint8Array) => btoa(String.fromCharCode(...data))
  .replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
function decode(value: string): Uint8Array<ArrayBuffer> {
  if (!value || !/^[A-Za-z0-9_+\-/]+={0,2}$/.test(value)) throw new Error("Invalid encrypted value");
  const padded = value.replaceAll("-", "+").replaceAll("_", "/") + "=".repeat((4 - value.length % 4) % 4);
  const binary = atob(padded);
  const result = new Uint8Array(binary.length);
  for (let index = 0; index < binary.length; index++) result[index] = binary.charCodeAt(index);
  return result;
}
async function importKey(encodedKey: string): Promise<CryptoKey> {
  const raw = decode(encodedKey);
  if (raw.length !== 32) throw new Error("SALON_SECRETS_KEY must contain 32 bytes");
  return await crypto.subtle.importKey("raw", raw, "AES-GCM", false, ["encrypt", "decrypt"]);
}

export async function encryptSalonSecret(plaintext: string, encodedKey: string): Promise<string> {
  const key = await importKey(encodedKey);
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const encrypted = new Uint8Array(await crypto.subtle.encrypt({ name: "AES-GCM", iv, additionalData: aad }, key, encoder.encode(plaintext)));
  return `v1.${encode(iv)}.${encode(encrypted)}`;
}

export async function decryptSalonSecret(envelope: string, encodedKey: string): Promise<string> {
  const parts = envelope.split(".");
  if (parts.length !== 3 || parts[0] !== "v1") throw new Error("Invalid salon secret envelope");
  const iv = decode(parts[1]);
  const ciphertext = decode(parts[2]);
  if (iv.length !== 12 || ciphertext.length < 16) throw new Error("Invalid salon secret envelope");
  const key = await importKey(encodedKey);
  const plaintext = await crypto.subtle.decrypt({ name: "AES-GCM", iv, additionalData: aad }, key, ciphertext);
  return new TextDecoder().decode(plaintext);
}
