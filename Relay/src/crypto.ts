// Encoding and signature checks. Keys are P-256 public keys as SubjectPublicKeyInfo (DER) in base64url; signatures
// are ECDSA P-256 with SHA-256 in IEEE P1363 form (r || s, 64 bytes), the form WebCrypto and .NET produce.

const encoder = new TextEncoder();

export function b64uEncode(data: ArrayBuffer | Uint8Array): string {
  const bytes = data instanceof Uint8Array ? data : new Uint8Array(data);
  let text = "";
  for (let i = 0; i < bytes.length; i++) text += String.fromCharCode(bytes[i]);
  return btoa(text).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

export function b64uDecode(text: string): Uint8Array<ArrayBuffer> | null {
  if (!/^[A-Za-z0-9_-]*$/.test(text) || text.length % 4 === 1) return null;
  const padded = text.replace(/-/g, "+").replace(/_/g, "/") + "===".slice((text.length + 3) % 4);
  try {
    const binary = atob(padded);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return bytes;
  } catch {
    return null;
  }
}

export async function sha256(data: string | Uint8Array<ArrayBuffer>): Promise<Uint8Array<ArrayBuffer>> {
  const bytes = typeof data === "string" ? encoder.encode(data) : data;
  return new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
}

export async function sha256B64u(data: string | Uint8Array<ArrayBuffer>): Promise<string> {
  return b64uEncode(await sha256(data));
}

export function randomId(bytes = 16): string {
  return b64uEncode(crypto.getRandomValues(new Uint8Array(bytes)));
}

/** The id of a PC or a phone: the first 16 bytes of the SHA-256 of its public key, in base64url. */
export async function idFromKey(spki: string): Promise<string | null> {
  const der = b64uDecode(spki);
  if (!der || der.length === 0) return null;
  return b64uEncode((await sha256(der)).slice(0, 16));
}

const keyCache = new Map<string, CryptoKey>();

async function importVerifyKey(spki: string): Promise<CryptoKey | null> {
  const cached = keyCache.get(spki);
  if (cached) return cached;
  const der = b64uDecode(spki);
  if (!der || der.length < 64 || der.length > 200) return null;
  try {
    const key = await crypto.subtle.importKey("spki", der, { name: "ECDSA", namedCurve: "P-256" }, false, ["verify"]);
    if (keyCache.size >= 64) keyCache.clear();
    keyCache.set(spki, key);
    return key;
  } catch {
    return null;
  }
}

/** True when spki is a P-256 public key. */
export async function isP256Key(spki: string): Promise<boolean> {
  return (await importVerifyKey(spki)) !== null;
}

export async function verifySignature(spki: string, text: string, signature: string): Promise<boolean> {
  const sig = b64uDecode(signature);
  if (!sig || sig.length !== 64) return false;
  const key = await importVerifyKey(spki);
  if (!key) return false;
  try {
    return await crypto.subtle.verify({ name: "ECDSA", hash: "SHA-256" }, key, sig, encoder.encode(text));
  } catch {
    return false;
  }
}

/** Compares two strings in constant time for equal lengths. */
export function sameText(a: string, b: string): boolean {
  const left = encoder.encode(a);
  const right = encoder.encode(b);
  return left.length === right.length && crypto.subtle.timingSafeEqual(left, right);
}
