// Push through Firebase Cloud Messaging (HTTP v1). The relay signs in with a service account: it signs a JWT with
// the account's key, trades it for an access token (valid about an hour) and sends data-only messages. The data holds
// ids and the encrypted body, never readable text.

import { b64uEncode } from "./crypto";

export interface ServiceAccount {
  projectId: string;
  clientEmail: string;
  privateKey: string;
  tokenUri: string;
}

export interface AccessToken {
  token: string;
  /** Epoch milliseconds after which it must not be used. */
  expires: number;
}

/** Where the access token is kept between wake-ups of the mailbox. */
export interface AccessTokenStore {
  load(): AccessToken | null;
  save(token: AccessToken | null): void;
}

export type PushOutcome = "sent" | "dropped_token" | "failed";

export const FCM_SCOPE = "https://www.googleapis.com/auth/firebase.messaging";
const GOOGLE_TOKEN_URI = "https://oauth2.googleapis.com/token";
/** FCM's limit is 4096 bytes of keys and values; the rest is margin. */
const DATA_BUDGET = 3900;

/** Reads the service account key JSON that Firebase gives (Project settings > Service accounts). */
export function parseServiceAccount(text: string | undefined): ServiceAccount | null {
  if (!text) return null;
  try {
    const raw = JSON.parse(text) as Record<string, unknown>;
    const projectId = raw.project_id;
    const clientEmail = raw.client_email;
    const privateKey = raw.private_key;
    const tokenUri = raw.token_uri ?? GOOGLE_TOKEN_URI;
    if (typeof projectId !== "string" || !/^[a-z0-9-]{1,64}$/.test(projectId)) return null;
    if (typeof clientEmail !== "string" || !clientEmail.includes("@")) return null;
    if (typeof privateKey !== "string" || !privateKey.includes("PRIVATE KEY")) return null;
    if (typeof tokenUri !== "string" || !tokenUri.startsWith("https://")) return null;
    return { projectId, clientEmail, privateKey, tokenUri };
  } catch {
    return null;
  }
}

/** The data of one push. The body goes along only if it fits; otherwise the app fetches it from the mailbox. */
export function pushData(pcId: string, id: string, kind: string, body: string): Record<string, string> {
  const data: Record<string, string> = { v: "1", pc: pcId, id, kind };
  const size = Object.entries(data).reduce((sum, [k, v]) => sum + k.length + v.length, 0);
  if (size + 4 + body.length <= DATA_BUDGET) data.body = body;
  return data;
}

const signingKeys = new Map<string, Promise<CryptoKey>>();

function signingKey(account: ServiceAccount): Promise<CryptoKey> {
  let key = signingKeys.get(account.privateKey);
  if (!key) {
    const pem = account.privateKey.replace(/-----(BEGIN|END) PRIVATE KEY-----/g, "").replace(/\s+/g, "");
    const der = Uint8Array.from(atob(pem), (c) => c.charCodeAt(0));
    key = crypto.subtle.importKey("pkcs8", der, { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" }, false, ["sign"]);
    key.catch(() => signingKeys.delete(account.privateKey));
    signingKeys.set(account.privateKey, key);
  }
  return key;
}

async function signedAssertion(account: ServiceAccount, now: number): Promise<string> {
  const encoder = new TextEncoder();
  const iat = Math.floor(now / 1000);
  const header = b64uEncode(encoder.encode(JSON.stringify({ alg: "RS256", typ: "JWT" })));
  const claims = b64uEncode(
    encoder.encode(
      JSON.stringify({ iss: account.clientEmail, scope: FCM_SCOPE, aud: account.tokenUri, iat, exp: iat + 3600 }),
    ),
  );
  const unsigned = `${header}.${claims}`;
  const signature = await crypto.subtle.sign("RSASSA-PKCS1-v1_5", await signingKey(account), encoder.encode(unsigned));
  return `${unsigned}.${b64uEncode(signature)}`;
}

async function errorCode(response: Response): Promise<string | null> {
  try {
    const body = (await response.json()) as { error?: { details?: { errorCode?: unknown }[] } };
    for (const detail of body.error?.details ?? []) {
      if (typeof detail.errorCode === "string") return detail.errorCode;
    }
  } catch {
    // Not JSON.
  }
  return null;
}

export class Fcm {
  constructor(
    private readonly account: ServiceAccount,
    private readonly store: AccessTokenStore,
  ) {}

  async send(token: string, data: Record<string, string>, ttlSeconds: number, collapseKey?: string): Promise<PushOutcome> {
    let access = await this.accessToken(false);
    if (!access) return "failed";
    let response = await this.post(access, token, data, ttlSeconds, collapseKey);
    if (response.status === 401) {
      await response.body?.cancel();
      access = await this.accessToken(true);
      if (!access) return "failed";
      response = await this.post(access, token, data, ttlSeconds, collapseKey);
    }
    if (response.ok) {
      await response.body?.cancel();
      return "sent";
    }
    const code = await errorCode(response);
    // UNREGISTERED (404): the app was removed or the token changed. SENDER_ID_MISMATCH: the token belongs to
    // another Firebase project and will never work here.
    if (response.status === 404 || code === "UNREGISTERED" || code === "SENDER_ID_MISMATCH") return "dropped_token";
    return "failed";
  }

  private post(access: string, token: string, data: Record<string, string>, ttlSeconds: number, collapseKey?: string) {
    const android: Record<string, string> = { priority: "high", ttl: `${ttlSeconds}s` };
    if (collapseKey) android.collapse_key = collapseKey;
    return fetch(`https://fcm.googleapis.com/v1/projects/${this.account.projectId}/messages:send`, {
      method: "POST",
      headers: { Authorization: `Bearer ${access}`, "Content-Type": "application/json" },
      body: JSON.stringify({ message: { token, data, android } }),
    });
  }

  /** Pushes sent at the same time share one token request. */
  private inFlight: Promise<string | null> | null = null;

  private accessToken(refresh: boolean): Promise<string | null> {
    if (!refresh) {
      const saved = this.store.load();
      if (saved && saved.expires > Date.now()) return Promise.resolve(saved.token);
    }
    if (!this.inFlight) {
      this.inFlight = this.fetchAccessToken().finally(() => {
        this.inFlight = null;
      });
    }
    return this.inFlight;
  }

  private async fetchAccessToken(): Promise<string | null> {
    const now = Date.now();
    try {
      const assertion = await signedAssertion(this.account, now);
      const response = await fetch(this.account.tokenUri, {
        method: "POST",
        headers: { "Content-Type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams({ grant_type: "urn:ietf:params:oauth:grant-type:jwt-bearer", assertion }).toString(),
      });
      if (!response.ok) {
        await response.body?.cancel();
        this.store.save(null);
        return null;
      }
      const body = (await response.json()) as { access_token?: unknown; expires_in?: unknown };
      if (typeof body.access_token !== "string") return null;
      const lifetime = typeof body.expires_in === "number" ? body.expires_in : 3600;
      // Renew five minutes early.
      this.store.save({ token: body.access_token, expires: now + Math.max(60, lifetime - 300) * 1000 });
      return body.access_token;
    } catch {
      return null;
    }
  }
}
