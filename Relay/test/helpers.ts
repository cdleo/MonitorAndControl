// Test stand-ins for the PC and a phone. The signed texts are written out here again on purpose, from PROTOCOL.md,
// so a change in src/ that breaks the wire format fails the tests.

import { exports } from "cloudflare:workers";

export const ORIGIN = "https://relay.test";
const encoder = new TextEncoder();

export type Frame = Record<string, any>;

export function b64u(data: ArrayBuffer | Uint8Array): string {
  const bytes = data instanceof Uint8Array ? data : new Uint8Array(data);
  return btoa(String.fromCharCode(...bytes)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

export function fromB64u(text: string): Uint8Array<ArrayBuffer> {
  const binary = atob(text.replace(/-/g, "+").replace(/_/g, "/") + "===".slice((text.length + 3) % 4));
  return Uint8Array.from(binary, (c) => c.charCodeAt(0));
}

export async function sha256(data: string | Uint8Array<ArrayBuffer>): Promise<string> {
  return b64u(await crypto.subtle.digest("SHA-256", typeof data === "string" ? encoder.encode(data) : data));
}

export function newId(bytes = 16): string {
  return b64u(crypto.getRandomValues(new Uint8Array(bytes)));
}

/** Some base64url that stands for an encrypted body. */
export function fakeBody(chars = 64): string {
  return newId(Math.ceil((chars * 3) / 4)).slice(0, chars);
}

export interface Identity {
  id: string;
  spki: string;
  sign(text: string): Promise<string>;
  verify(text: string, signature: string): Promise<boolean>;
}

export async function newIdentity(): Promise<Identity> {
  const pair = (await crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, true, [
    "sign",
    "verify",
  ])) as CryptoKeyPair;
  const spkiBytes = new Uint8Array((await crypto.subtle.exportKey("spki", pair.publicKey)) as ArrayBuffer);
  const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", spkiBytes));
  return {
    id: b64u(digest.slice(0, 16)),
    spki: b64u(spkiBytes),
    sign: async (text) =>
      b64u(await crypto.subtle.sign({ name: "ECDSA", hash: "SHA-256" }, pair.privateKey, encoder.encode(text))),
    verify: (text, signature) =>
      crypto.subtle.verify({ name: "ECDSA", hash: "SHA-256" }, pair.publicKey, fromB64u(signature), encoder.encode(text)),
  };
}

export function relayFetch(path: string, init?: RequestInit): Promise<Response> {
  return (exports as any).default.fetch(new Request(ORIGIN + path, init));
}

/** A PC connected to its mailbox. Frames are queued until a test asks for them. */
export class Pc {
  private frames: Frame[] = [];
  private waiters: { type: string; resolve: (f: Frame) => void }[] = [];
  private closeWaiters: ((c: { code: number; reason: string }) => void)[] = [];
  closed: { code: number; reason: string } | null = null;

  private constructor(
    readonly identity: Identity,
    readonly ws: WebSocket,
  ) {
    ws.addEventListener("message", (event) => {
      if (event.data === "pong") return;
      const frame = JSON.parse(event.data as string) as Frame;
      const i = this.waiters.findIndex((w) => w.type === frame.type);
      if (i >= 0) this.waiters.splice(i, 1)[0].resolve(frame);
      else this.frames.push(frame);
    });
    ws.addEventListener("close", (event) => {
      this.closed = { code: event.code, reason: event.reason };
      this.closeWaiters.splice(0).forEach((w) => w(this.closed!));
    });
  }

  /** Opens the socket; does not answer the challenge. */
  static async open(identity: Identity, key = identity.spki): Promise<Pc> {
    const response = await relayFetch(`/v1/pcs/${identity.id}/socket?key=${key}`, { headers: { Upgrade: "websocket" } });
    if (response.status !== 101 || !response.webSocket) {
      throw new Error(`socket refused: ${response.status} ${await response.text()}`);
    }
    response.webSocket.accept();
    return new Pc(identity, response.webSocket);
  }

  /** Opens the socket and answers the challenge; returns the "ready" frame. */
  static async connect(identity?: Identity): Promise<{ pc: Pc; ready: Frame }> {
    const pc = await Pc.open(identity ?? (await newIdentity()));
    const challenge = await pc.next("challenge");
    pc.send({ type: "hello", sig: await pc.identity.sign(`mc1/pc-hello\n${pc.identity.id}\n${challenge.nonce}`) });
    return { pc, ready: await pc.next("ready") };
  }

  get id(): string {
    return this.identity.id;
  }

  send(frame: Frame): void {
    this.ws.send(JSON.stringify(frame));
  }

  next(type: string, ms = 3000): Promise<Frame> {
    const i = this.frames.findIndex((f) => f.type === type);
    if (i >= 0) return Promise.resolve(this.frames.splice(i, 1)[0]);
    return new Promise((resolve, reject) => {
      const waiter = { type, resolve: (f: Frame) => (clearTimeout(timer), resolve(f)) };
      const timer = setTimeout(() => {
        this.waiters.splice(this.waiters.indexOf(waiter), 1);
        reject(new Error(`no "${type}" frame within ${ms} ms; queued: ${JSON.stringify(this.frames)}`));
      }, ms);
      this.waiters.push(waiter);
    });
  }

  /** Frames received and not yet taken. */
  pending(): Frame[] {
    return [...this.frames];
  }

  waitClose(ms = 3000): Promise<{ code: number; reason: string }> {
    if (this.closed) return Promise.resolve(this.closed);
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error("socket not closed")), ms);
      this.closeWaiters.push((c) => (clearTimeout(timer), resolve(c)));
    });
  }

  /** Sends a frame and waits for the reply of the given type. */
  async request(frame: Frame, replyType: string): Promise<Frame> {
    this.send(frame);
    return this.next(replyType);
  }

  /** Opens pairing; returns the code the QR would carry. */
  async openPairing(minutes = 10): Promise<string> {
    const code = newId(32);
    const reply = await this.request({ type: "pairing", open: true, minutes, codeHash: await sha256(code) }, "pairing");
    if (!reply.open) throw new Error("pairing did not open");
    return code;
  }

  close(): void {
    try {
      this.ws.close(1000, "test done");
    } catch {
      // Already closed.
    }
  }
}

export interface PhoneRequestOptions {
  time?: number;
  /** Signs with this identity but sends another phone id. */
  claimId?: string;
  /** Changes the body after signing. */
  tamper?: (raw: string) => string;
}

/** A phone's signed request, as PROTOCOL.md describes. */
export async function phoneRequest(
  phone: Identity,
  pcId: string,
  method: string,
  action: string,
  body?: unknown,
  options: PhoneRequestOptions = {},
): Promise<Response> {
  const target = `/v1/pcs/${pcId}/${action}`;
  const raw = body === undefined ? "" : typeof body === "string" ? body : JSON.stringify(body);
  const time = String(options.time ?? Date.now());
  const signature = await phone.sign(`mc1/phone\n${method}\n${target.split("#")[0]}\n${time}\n${await sha256(raw)}`);
  const headers: Record<string, string> = {
    "MC-Phone": options.claimId ?? phone.id,
    "MC-Time": time,
    "MC-Signature": signature,
  };
  if (raw) headers["Content-Type"] = "application/json";
  const sent = options.tamper ? options.tamper(raw) : raw;
  return relayFetch(target, { method, headers, body: sent || undefined });
}

/** Pairs a phone with the PC and approves it; returns the phone. */
export async function pairedPhone(pc: Pc, token: string | undefined = `fcm-${newId()}`): Promise<Identity> {
  const phone = await newIdentity();
  const code = await pc.openPairing();
  const response = await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, code, token, body: fakeBody() });
  if (response.status !== 202) throw new Error(`pair: ${response.status} ${await response.text()}`);
  await pc.next("pairRequest");
  const phones = await pc.request({ type: "approve", phone: phone.id }, "phones");
  if (!phones.phones.some((p: Frame) => p.id === phone.id && p.state === "approved")) throw new Error("not approved");
  return phone;
}

/** Publishes one message for the given phones and returns the ack. */
export async function publish(
  pc: Pc,
  phones: Identity[],
  options: { kind?: string; push?: boolean; ttl?: number; body?: string; id?: string } = {},
): Promise<Frame> {
  const id = options.id ?? newId();
  const to = Object.fromEntries(phones.map((p) => [p.id, options.body ?? fakeBody()]));
  const frame: Frame = { type: "publish", id, kind: options.kind ?? "ask", to, push: options.push ?? false };
  if (options.ttl !== undefined) frame.ttl = options.ttl;
  pc.send(frame);
  return pc.next("ack");
}
