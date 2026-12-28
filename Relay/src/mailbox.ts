// One mailbox per PC (a Durable Object named by the PC's id). The PC keeps a WebSocket open to it; phones use HTTPS.
// The mailbox checks who is who (signatures), keeps messages for a short time and sends pushes. It never sees what a
// message says: bodies are encrypted between the PC and each phone.

import { DurableObject } from "cloudflare:workers";
import { idFromKey, isP256Key, randomId, sameText, sha256B64u, verifySignature } from "./crypto";
import { Fcm, parseServiceAccount, pushData, type AccessToken, type PushOutcome } from "./fcm";
import {
  B64U_RE,
  FCM_TOKEN_RE,
  HEADER_PHONE,
  HEADER_SIGNATURE,
  HEADER_TIME,
  ID32_RE,
  ID_RE,
  KIND_RE,
  LIMITS,
  PROTOCOL_VERSION,
  TIME_RE,
  pcHelloText,
  phoneRequestText,
} from "./protocol";

/** Kept on each PC socket, so it survives the mailbox's hibernation. */
interface PcSocket {
  sid: string;
  pcId: string;
  key: string;
  /** The challenge, until the PC answers it. */
  nonce: string;
  authed: boolean;
  openedAt: number;
  /** Last frame from the PC (pings answered automatically are read separately). */
  lastAt: number;
}

interface PhoneRow extends Record<string, SqlStorageValue> {
  id: string;
  key: string;
  token: string | null;
  state: "pending" | "approved";
  created_at: number;
  approved_at: number | null;
  last_seen: number | null;
  pair_time: string | null;
  pair_raw: string | null;
  pair_sig: string | null;
}

type Frame = Record<string, unknown>;

const SCHEMA = [
  `CREATE TABLE IF NOT EXISTS meta (k TEXT PRIMARY KEY, v TEXT NOT NULL)`,
  `CREATE TABLE IF NOT EXISTS phones (
     id TEXT PRIMARY KEY, key TEXT NOT NULL, token TEXT, state TEXT NOT NULL, created_at INTEGER NOT NULL,
     approved_at INTEGER, last_seen INTEGER, pair_time TEXT, pair_raw TEXT, pair_sig TEXT)`,
  `CREATE TABLE IF NOT EXISTS outbox (
     seq INTEGER PRIMARY KEY AUTOINCREMENT, id TEXT NOT NULL, phone TEXT NOT NULL, kind TEXT NOT NULL,
     body TEXT NOT NULL, created_at INTEGER NOT NULL, expires_at INTEGER NOT NULL, UNIQUE (id, phone))`,
  `CREATE INDEX IF NOT EXISTS outbox_phone ON outbox (phone, seq)`,
  `CREATE TABLE IF NOT EXISTS inbox (
     id TEXT PRIMARY KEY, phone TEXT NOT NULL, time TEXT NOT NULL, raw TEXT NOT NULL, sig TEXT NOT NULL,
     received_at INTEGER NOT NULL, expires_at INTEGER NOT NULL, delivered INTEGER NOT NULL DEFAULT 0)`,
  `CREATE TABLE IF NOT EXISTS rate (subject TEXT NOT NULL, slot INTEGER NOT NULL, count INTEGER NOT NULL,
     PRIMARY KEY (subject, slot))`,
];

const PATH_RE = /^\/v1\/pcs\/([A-Za-z0-9_-]{22})\/(socket|pair|status|messages|token|phone)$/;
const ALLOWED: Record<string, string[]> = {
  socket: ["GET"],
  pair: ["POST"],
  status: ["GET"],
  messages: ["GET", "POST"],
  token: ["PUT"],
  phone: ["DELETE"],
};

function json(status: number, body: unknown, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json", "Cache-Control": "no-store", ...headers },
  });
}

function failure(status: number, error: string, extra: Record<string, unknown> = {}): Response {
  return json(status, { error, ...extra });
}

function isBody(value: unknown): value is string {
  return typeof value === "string" && value.length > 0 && value.length <= LIMITS.bodyChars && B64U_RE.test(value);
}

function isKey(value: unknown): value is string {
  return typeof value === "string" && value.length <= 300 && B64U_RE.test(value);
}

function refOf(frame: Frame): string | undefined {
  return typeof frame.ref === "string" && frame.ref.length <= 64 ? frame.ref : undefined;
}

async function readBody(request: Request): Promise<Uint8Array<ArrayBuffer> | null> {
  const declared = Number(request.headers.get("Content-Length") ?? "0");
  if (!Number.isFinite(declared) || declared > LIMITS.requestBytes) return null;
  const bytes = new Uint8Array(await request.arrayBuffer());
  return bytes.length > LIMITS.requestBytes ? null : bytes;
}

function parseJson(bytes: Uint8Array<ArrayBuffer>): Record<string, unknown> | null {
  try {
    const value = JSON.parse(new TextDecoder("utf-8", { fatal: true, ignoreBOM: true }).decode(bytes));
    return value && typeof value === "object" && !Array.isArray(value) ? (value as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

function send(ws: WebSocket, frame: Frame): void {
  try {
    ws.send(JSON.stringify(frame));
  } catch {
    // The PC went away; it gets the state again when it reconnects.
  }
}

export class Mailbox extends DurableObject<Env> {
  private readonly sql: SqlStorage;
  private lastCleanup = 0;
  private fcm: Fcm | null | undefined;

  constructor(ctx: DurableObjectState, env: Env) {
    super(ctx, env);
    this.sql = ctx.storage.sql;
    for (const statement of SCHEMA) this.sql.exec(statement);
    // The PC sends "ping" every few minutes; the runtime answers without waking the mailbox, and the time of the last
    // answer tells whether the PC is still there.
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));
  }

  // ---- HTTP -------------------------------------------------------------------------------------------------------

  override async fetch(request: Request): Promise<Response> {
    const url = new URL(request.url);
    const match = PATH_RE.exec(url.pathname);
    if (!match) return failure(404, "not_found");
    const [, pcId, action] = match;
    if (!ALLOWED[action].includes(request.method)) return failure(405, "method_not_allowed");
    const now = Date.now();
    this.cleanup(now);

    if (action === "socket") return this.openSocket(request, url, pcId, now);
    if (!this.meta("pc_key")) return failure(404, "unknown_pc");

    const body = await readBody(request);
    if (!body) return failure(413, "too_large");
    if (action === "pair") return this.pair(request, url, body, now);

    const auth = await this.authPhone(request, url, body, now);
    if (auth instanceof Response) return auth;
    const phone = auth;
    this.touchPhone(phone, now);

    switch (action) {
      case "status":
        return this.status(phone, now);
      case "messages":
        if (phone.state !== "approved") return failure(403, "not_approved");
        return request.method === "GET" ? this.readMessages(phone, url, now) : this.postMessage(request, phone, body, now);
      case "token":
        return this.updateToken(phone, body);
      default:
        return this.removeSelf(phone);
    }
  }

  /** Checks the signature of a phone's request. For /pair the key comes in the body; otherwise it is the stored one. */
  private async authPhone(
    request: Request,
    url: URL,
    body: Uint8Array<ArrayBuffer>,
    now: number,
    newKey?: string,
  ): Promise<PhoneRow | Response> {
    const phoneId = request.headers.get(HEADER_PHONE) ?? "";
    const time = request.headers.get(HEADER_TIME) ?? "";
    const signature = request.headers.get(HEADER_SIGNATURE) ?? "";
    if (!ID_RE.test(phoneId) || !TIME_RE.test(time) || signature.length > 100) return failure(401, "bad_auth");
    if (Math.abs(now - Number(time)) > LIMITS.clockSkewMs) return failure(401, "clock_skew", { time: now });

    const row = this.phone(phoneId);
    let key: string;
    if (newKey !== undefined) {
      if ((await idFromKey(newKey)) !== phoneId) return failure(400, "key_mismatch");
      key = newKey;
    } else if (row) {
      key = row.key;
    } else {
      return failure(401, "unknown_phone");
    }
    const text = phoneRequestText(request.method, url.pathname + url.search, time, await sha256B64u(body));
    if (!(await verifySignature(key, text, signature))) return failure(401, "bad_signature");
    return row ?? ({ id: phoneId, key } as PhoneRow);
  }

  private touchPhone(phone: PhoneRow, now: number): void {
    if (phone.last_seen === null || now - phone.last_seen > 5 * 60_000) {
      this.sql.exec(`UPDATE phones SET last_seen = ? WHERE id = ?`, now, phone.id);
    }
  }

  private async pair(request: Request, url: URL, body: Uint8Array<ArrayBuffer>, now: number) {
    const until = Number(this.meta("pairing_until") ?? "0");
    const codeHash = this.meta("pairing_code") ?? "";
    if (until <= now || !codeHash) return failure(403, "pairing_closed");

    const fields = parseJson(body);
    if (!fields) return failure(400, "bad_json");
    const { key, code, token } = fields;
    if (!isKey(key) || !(await isP256Key(key))) return failure(400, "bad_key");
    if (typeof code !== "string" || !ID32_RE.test(code)) return failure(400, "bad_code");
    if (!isBody(fields.body)) return failure(400, "bad_body");
    if (token !== undefined && (typeof token !== "string" || !FCM_TOKEN_RE.test(token))) return failure(400, "bad_token");
    if (!sameText(await sha256B64u(code), codeHash)) return failure(403, "bad_code");

    const auth = await this.authPhone(request, url, body, now, key);
    if (auth instanceof Response) return auth;
    const existing = this.phone(auth.id);
    const pushToken = typeof token === "string" ? token : null;
    if (existing?.state === "approved") {
      this.sql.exec(`UPDATE phones SET token = ?, last_seen = ? WHERE id = ?`, pushToken, now, auth.id);
      return json(200, { status: "approved" });
    }

    const time = request.headers.get(HEADER_TIME) ?? "";
    const raw = new TextDecoder().decode(body);
    const signature = request.headers.get(HEADER_SIGNATURE) ?? "";
    if (existing) {
      this.sql.exec(
        `UPDATE phones SET token = ?, pair_time = ?, pair_raw = ?, pair_sig = ?, last_seen = ? WHERE id = ?`,
        pushToken, time, raw, signature, now, auth.id,
      );
    } else {
      if (this.count("pending") >= LIMITS.pending) return failure(409, "too_many_pending");
      if (this.count("approved") >= LIMITS.phones) return failure(409, "too_many_phones");
      this.sql.exec(
        `INSERT INTO phones (id, key, token, state, created_at, last_seen, pair_time, pair_raw, pair_sig)
         VALUES (?, ?, ?, 'pending', ?, ?, ?, ?, ?)`,
        auth.id, key, pushToken, now, now, time, raw, signature,
      );
    }
    const pc = this.pcSocket();
    if (pc) send(pc.ws, { type: "pairRequest", phone: auth.id, time, raw, sig: signature });
    return json(202, { status: "pending" });
  }

  private status(phone: PhoneRow, now: number): Response {
    return json(200, {
      protocol: PROTOCOL_VERSION,
      time: now,
      pc: { online: this.isOnline(now), lastSeen: this.lastSeen() },
      phone: { state: phone.state, push: phone.token !== null },
    });
  }

  private readMessages(phone: PhoneRow, url: URL, now: number): Response {
    const after = Number(url.searchParams.get("after") ?? "0");
    if (!Number.isSafeInteger(after) || after < 0) return failure(400, "bad_cursor");
    const rows = this.sql
      .exec<{ seq: number; id: string; kind: string; body: string; created_at: number; expires_at: number }>(
        `SELECT seq, id, kind, body, created_at, expires_at FROM outbox
         WHERE phone = ? AND seq > ? AND expires_at > ? ORDER BY seq LIMIT ?`,
        phone.id, after, now, LIMITS.pageSize,
      )
      .toArray();
    return json(200, {
      messages: rows.map((r) => ({ seq: r.seq, id: r.id, kind: r.kind, at: r.created_at, expires: r.expires_at, body: r.body })),
      next: rows.length ? rows[rows.length - 1].seq : after,
      more: rows.length === LIMITS.pageSize,
    });
  }

  private postMessage(request: Request, phone: PhoneRow, body: Uint8Array<ArrayBuffer>, now: number): Response {
    const message = parseJson(body);
    if (!message) return failure(400, "bad_json");
    const id = message.id;
    if (typeof id !== "string" || !ID_RE.test(id)) return failure(400, "bad_id");
    if (!isBody(message.body)) return failure(400, "bad_body");
    if (this.sql.exec(`SELECT 1 FROM inbox WHERE id = ?`, id).toArray().length) {
      return json(202, { status: "duplicate" });
    }
    if (!this.hit(`phone:${phone.id}`, 10 * 60_000, LIMITS.phoneSendsPer10Minutes, now)) {
      return failure(429, "rate_limited");
    }
    // The PC checks the phone's signature itself, so it gets the request exactly as signed.
    const time = request.headers.get(HEADER_TIME) ?? "";
    const sig = request.headers.get(HEADER_SIGNATURE) ?? "";
    const raw = new TextDecoder().decode(body);
    this.sql.exec(
      `INSERT INTO inbox (id, phone, time, raw, sig, received_at, expires_at) VALUES (?, ?, ?, ?, ?, ?, ?)`,
      id, phone.id, time, raw, sig, now, now + LIMITS.inboxMs,
    );
    const pc = this.pcSocket();
    if (pc) send(pc.ws, { type: "message", id, from: phone.id, time, raw, sig });
    return json(202, { status: "queued", forwarded: pc !== null });
  }

  private updateToken(phone: PhoneRow, body: Uint8Array<ArrayBuffer>): Response {
    const request = parseJson(body);
    const token = request?.token;
    if (token !== null && (typeof token !== "string" || !FCM_TOKEN_RE.test(token))) return failure(400, "bad_token");
    this.sql.exec(`UPDATE phones SET token = ? WHERE id = ?`, token, phone.id);
    return json(200, { status: "ok" });
  }

  private removeSelf(phone: PhoneRow): Response {
    this.forget(phone.id);
    const pc = this.pcSocket();
    if (pc) send(pc.ws, { type: "phoneRemoved", phone: phone.id });
    return json(200, { status: "removed" });
  }

  // ---- PC socket --------------------------------------------------------------------------------------------------

  private async openSocket(request: Request, url: URL, pcId: string, now: number): Promise<Response> {
    if (request.headers.get("Upgrade")?.toLowerCase() !== "websocket") return failure(426, "websocket_required");
    const key = url.searchParams.get("key") ?? "";
    if (!isKey(key) || (await idFromKey(key)) !== pcId || !(await isP256Key(key))) return failure(403, "key_mismatch");
    const stored = this.meta("pc_key");
    if (stored && stored !== key) return failure(403, "key_mismatch");

    // Drop sockets that never answered the challenge.
    const waiting = this.ctx
      .getWebSockets("pc")
      .map((ws) => ({ ws, att: ws.deserializeAttachment() as PcSocket | null }))
      .filter((s) => !s.att?.authed)
      .sort((a, b) => (a.att?.openedAt ?? 0) - (b.att?.openedAt ?? 0));
    waiting.forEach((s, i) => {
      const old = !s.att || now - s.att.openedAt > LIMITS.helloMs;
      if (old || waiting.length - i >= LIMITS.unansweredSockets) this.closeSocket(s.ws, 4001, "hello_timeout");
    });

    const pair = new WebSocketPair();
    const [client, server] = [pair[0], pair[1]];
    this.ctx.acceptWebSocket(server, ["pc"]);
    const nonce = randomId(32);
    const attachment: PcSocket = { sid: randomId(), pcId, key, nonce, authed: false, openedAt: now, lastAt: now };
    server.serializeAttachment(attachment);
    send(server, { type: "challenge", protocol: PROTOCOL_VERSION, nonce, time: now });
    return new Response(null, { status: 101, webSocket: client });
  }

  override async webSocketMessage(ws: WebSocket, message: string | ArrayBuffer): Promise<void> {
    const att = ws.deserializeAttachment() as PcSocket | null;
    if (!att) return this.closeSocket(ws, 1011, "lost_state");
    if (typeof message !== "string") return this.closeSocket(ws, 1003, "text_only");
    if (message.length > LIMITS.frameChars) return this.closeSocket(ws, 1009, "too_large");
    let frame: Frame;
    try {
      const parsed: unknown = JSON.parse(message);
      if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) throw new Error("not an object");
      frame = parsed as Frame;
    } catch {
      if (!att.authed) return this.closeSocket(ws, 4001, "hello_expected");
      return send(ws, { type: "error", code: "bad_json" });
    }

    const now = Date.now();
    if (!att.authed) return this.hello(ws, att, frame, now);
    att.lastAt = now;
    ws.serializeAttachment(att);
    this.cleanup(now);

    switch (frame.type) {
      case "publish":
        return this.publish(ws, att, frame, now);
      case "done":
        return this.done(ws, frame);
      case "pairing":
        return this.pairing(ws, frame, now);
      case "approve":
      case "reject":
      case "revoke":
        return this.decide(ws, frame);
      case "phones":
        return send(ws, { type: "phones", ref: refOf(frame), phones: this.phoneList() });
      default:
        return send(ws, { type: "error", code: "unknown_type", ref: refOf(frame) });
    }
  }

  override async webSocketClose(ws: WebSocket, code: number, reason: string): Promise<void> {
    this.socketGone(ws);
    this.closeSocket(ws, code === 1005 || code === 1006 ? 1000 : code, reason);
  }

  override async webSocketError(ws: WebSocket): Promise<void> {
    this.socketGone(ws);
  }

  private socketGone(ws: WebSocket): void {
    const att = ws.deserializeAttachment() as PcSocket | null;
    if (att?.authed) this.setMeta("last_seen", String(Date.now()));
  }

  private closeSocket(ws: WebSocket, code: number, reason: string): void {
    try {
      ws.close(code, reason);
    } catch {
      // Already closed.
    }
  }

  private async hello(ws: WebSocket, att: PcSocket, frame: Frame, now: number): Promise<void> {
    if (now - att.openedAt > LIMITS.helloMs) return this.closeSocket(ws, 4001, "hello_timeout");
    if (frame.type !== "hello" || typeof frame.sig !== "string") return this.closeSocket(ws, 4001, "hello_expected");
    if (!(await verifySignature(att.key, pcHelloText(att.pcId, att.nonce), frame.sig))) {
      return this.closeSocket(ws, 4003, "bad_signature");
    }
    if (!this.meta("pc_key")) {
      this.setMeta("pc_key", att.key);
      this.setMeta("pc_id", att.pcId);
      this.setMeta("registered_at", String(now));
    }
    // One connection per PC: the newest wins.
    for (const other of this.ctx.getWebSockets("pc")) {
      const otherAtt = other.deserializeAttachment() as PcSocket | null;
      if (otherAtt?.authed && otherAtt.sid !== att.sid) this.closeSocket(other, 4000, "replaced");
    }
    att.authed = true;
    att.nonce = "";
    att.lastAt = now;
    ws.serializeAttachment(att);
    this.setMeta("last_seen", String(now));

    send(ws, {
      type: "ready",
      protocol: PROTOCOL_VERSION,
      pc: att.pcId,
      time: now,
      push: this.pushService() ? "on" : "off",
      pairing: this.pairingState(now),
      phones: this.phoneList(),
    });
    // What arrived while the PC was away.
    for (const p of this.sql.exec<PhoneRow>(`SELECT * FROM phones WHERE state = 'pending' ORDER BY created_at`)) {
      send(ws, { type: "pairRequest", phone: p.id, time: p.pair_time, raw: p.pair_raw, sig: p.pair_sig });
    }
    const queued = this.sql.exec<{ id: string; phone: string; time: string; raw: string; sig: string }>(
      `SELECT id, phone, time, raw, sig FROM inbox WHERE delivered = 0 AND expires_at > ? ORDER BY received_at`,
      now,
    );
    for (const m of queued) send(ws, { type: "message", id: m.id, from: m.phone, time: m.time, raw: m.raw, sig: m.sig });
  }

  private async publish(ws: WebSocket, att: PcSocket, frame: Frame, now: number): Promise<void> {
    const ref = refOf(frame);
    const { id, kind, to } = frame;
    const ttl = frame.ttl ?? LIMITS.ttlDefaultSeconds;
    if (typeof id !== "string" || !ID_RE.test(id)) return send(ws, { type: "error", code: "bad_id", ref });
    if (typeof kind !== "string" || !KIND_RE.test(kind)) return send(ws, { type: "error", code: "bad_kind", ref: id });
    if (!Number.isInteger(ttl) || (ttl as number) < LIMITS.ttlMinSeconds || (ttl as number) > LIMITS.ttlMaxSeconds) {
      return send(ws, { type: "error", code: "bad_ttl", ref: id });
    }
    const entries = to && typeof to === "object" && !Array.isArray(to) ? Object.entries(to as Record<string, unknown>) : [];
    if (entries.length === 0 || entries.length > LIMITS.phones || entries.some(([p, b]) => !ID_RE.test(p) || !isBody(b))) {
      return send(ws, { type: "error", code: "bad_recipients", ref: id });
    }
    if (!this.hit("pc", 60 * 60_000, LIMITS.pcPublishesPerHour, now)) {
      return send(ws, { type: "error", code: "rate_limited", ref: id });
    }

    const approved = new Map(
      this.sql
        .exec<{ id: string; token: string | null }>(`SELECT id, token FROM phones WHERE state = 'approved'`)
        .toArray()
        .map((p) => [p.id, p.token]),
    );
    const stored: { phone: string; body: string }[] = [];
    const unknown: string[] = [];
    const expires = now + (ttl as number) * 1000;
    for (const [phone, body] of entries as [string, string][]) {
      if (!approved.has(phone)) {
        unknown.push(phone);
        continue;
      }
      // Only the newest state matters.
      if (kind === "state") this.sql.exec(`DELETE FROM outbox WHERE phone = ? AND kind = 'state'`, phone);
      this.sql.exec(
        `INSERT OR IGNORE INTO outbox (id, phone, kind, body, created_at, expires_at) VALUES (?, ?, ?, ?, ?, ?)`,
        id, phone, kind, body, now, expires,
      );
      stored.push({ phone, body });
    }
    this.sql.exec(
      `DELETE FROM outbox WHERE seq <= (SELECT seq FROM outbox ORDER BY seq DESC LIMIT 1 OFFSET ?)`,
      LIMITS.outboxRows,
    );

    const fcm = this.pushService();
    const pushed: string[] = [];
    const failed: string[] = [];
    if (frame.push === true && fcm) {
      const outcomes = await Promise.all(
        stored.map(async ({ phone, body }): Promise<[string, PushOutcome | "no_token"]> => {
          const token = approved.get(phone);
          if (!token) return [phone, "no_token"];
          const outcome = await fcm.send(token, pushData(att.pcId, id, kind, body), ttl as number, kind === "state" ? "state" : undefined);
          return [phone, outcome];
        }),
      );
      for (const [phone, outcome] of outcomes) {
        if (outcome === "sent") pushed.push(phone);
        else failed.push(phone);
        if (outcome === "dropped_token") this.sql.exec(`UPDATE phones SET token = NULL WHERE id = ?`, phone);
      }
    }
    send(ws, {
      type: "ack",
      id,
      stored: stored.map((s) => s.phone),
      unknown,
      pushed,
      failed,
      push: fcm ? "on" : "off",
    });
  }

  private done(ws: WebSocket, frame: Frame): void {
    const ids = Array.isArray(frame.ids) ? frame.ids : null;
    if (!ids || ids.length > LIMITS.doneIds || ids.some((i) => typeof i !== "string" || !ID_RE.test(i))) {
      return send(ws, { type: "error", code: "bad_ids", ref: refOf(frame) });
    }
    // Keep the id, not the message, so the same request cannot be sent again.
    for (const id of ids as string[]) {
      this.sql.exec(
        `UPDATE inbox SET delivered = 1, raw = '', sig = '', expires_at = received_at + ? WHERE id = ?`,
        LIMITS.seenMs, id,
      );
    }
  }

  private pairing(ws: WebSocket, frame: Frame, now: number): void {
    const ref = refOf(frame);
    if (frame.open === true) {
      const minutes = frame.minutes ?? 10;
      if (!Number.isInteger(minutes) || (minutes as number) < 1 || (minutes as number) > LIMITS.pairingMaxMinutes) {
        return send(ws, { type: "error", code: "bad_minutes", ref });
      }
      if (typeof frame.codeHash !== "string" || !ID32_RE.test(frame.codeHash)) {
        return send(ws, { type: "error", code: "bad_code", ref });
      }
      this.setMeta("pairing_until", String(now + (minutes as number) * 60_000));
      this.setMeta("pairing_code", frame.codeHash);
    } else if (frame.open === false) {
      this.sql.exec(`DELETE FROM meta WHERE k IN ('pairing_until', 'pairing_code')`);
    } else {
      return send(ws, { type: "error", code: "bad_request", ref });
    }
    send(ws, { type: "pairing", ref, ...this.pairingState(now) });
  }

  private decide(ws: WebSocket, frame: Frame): void {
    const ref = refOf(frame);
    const phoneId = frame.phone;
    const row = typeof phoneId === "string" && ID_RE.test(phoneId) ? this.phone(phoneId) : null;
    if (!row || (frame.type !== "revoke" && row.state !== "pending")) {
      return send(ws, { type: "error", code: "unknown_phone", ref });
    }
    if (frame.type === "approve") {
      if (this.count("approved") >= LIMITS.phones) return send(ws, { type: "error", code: "too_many_phones", ref });
      this.sql.exec(
        `UPDATE phones SET state = 'approved', approved_at = ?, pair_time = NULL, pair_raw = NULL, pair_sig = NULL
         WHERE id = ?`,
        Date.now(), row.id,
      );
    } else {
      this.forget(row.id);
    }
    send(ws, { type: "phones", ref, phones: this.phoneList() });
  }

  // ---- Helpers ----------------------------------------------------------------------------------------------------

  private meta(k: string): string | null {
    const rows = this.sql.exec<{ v: string }>(`SELECT v FROM meta WHERE k = ?`, k).toArray();
    return rows.length ? rows[0].v : null;
  }

  private setMeta(k: string, v: string): void {
    this.sql.exec(`INSERT INTO meta (k, v) VALUES (?, ?) ON CONFLICT (k) DO UPDATE SET v = excluded.v`, k, v);
  }

  private phone(id: string): PhoneRow | null {
    const rows = this.sql.exec<PhoneRow>(`SELECT * FROM phones WHERE id = ?`, id).toArray();
    return rows.length ? rows[0] : null;
  }

  private count(state: "pending" | "approved"): number {
    return this.sql.exec<{ n: number }>(`SELECT COUNT(*) AS n FROM phones WHERE state = ?`, state).one().n;
  }

  private forget(phoneId: string): void {
    this.sql.exec(`DELETE FROM phones WHERE id = ?`, phoneId);
    this.sql.exec(`DELETE FROM outbox WHERE phone = ?`, phoneId);
    this.sql.exec(`DELETE FROM inbox WHERE phone = ? AND delivered = 0`, phoneId);
  }

  private phoneList() {
    return this.sql
      .exec<PhoneRow>(`SELECT * FROM phones ORDER BY created_at`)
      .toArray()
      .map((p) => ({
        id: p.id,
        key: p.key,
        state: p.state,
        createdAt: p.created_at,
        approvedAt: p.approved_at,
        lastSeen: p.last_seen,
        push: p.token !== null,
      }));
  }

  private pairingState(now: number): { open: boolean; until: number | null } {
    const until = Number(this.meta("pairing_until") ?? "0");
    return until > now ? { open: true, until } : { open: false, until: null };
  }

  private pcSocket(): { ws: WebSocket; att: PcSocket } | null {
    for (const ws of this.ctx.getWebSockets("pc")) {
      const att = ws.deserializeAttachment() as PcSocket | null;
      if (att?.authed) return { ws, att };
    }
    return null;
  }

  private lastActivity(): number | null {
    const pc = this.pcSocket();
    if (!pc) return null;
    const ping = this.ctx.getWebSocketAutoResponseTimestamp(pc.ws)?.getTime() ?? 0;
    return Math.max(pc.att.lastAt, ping);
  }

  private isOnline(now: number): boolean {
    const last = this.lastActivity();
    return last !== null && now - last <= LIMITS.onlineMs;
  }

  private lastSeen(): number | null {
    const last = this.lastActivity();
    if (last !== null) return last;
    const saved = this.meta("last_seen");
    return saved ? Number(saved) : null;
  }

  /** Counts one use of a limited action; false when the limit for the current window is used up. */
  private hit(subject: string, windowMs: number, limit: number, now: number): boolean {
    const slot = Math.floor(now / windowMs) * windowMs;
    const row = this.sql
      .exec<{ count: number }>(
        `INSERT INTO rate (subject, slot, count) VALUES (?, ?, 1)
         ON CONFLICT (subject, slot) DO UPDATE SET count = count + 1 RETURNING count`,
        subject, slot,
      )
      .one();
    return row.count <= limit;
  }

  private cleanup(now: number): void {
    if (now - this.lastCleanup < 60_000) return;
    this.lastCleanup = now;
    this.sql.exec(`DELETE FROM outbox WHERE expires_at <= ?`, now);
    this.sql.exec(`DELETE FROM inbox WHERE expires_at <= ?`, now);
    this.sql.exec(`DELETE FROM phones WHERE state = 'pending' AND created_at <= ?`, now - LIMITS.pendingMs);
    this.sql.exec(`DELETE FROM rate WHERE slot < ?`, now - 2 * 60 * 60_000);
  }

  private pushService(): Fcm | null {
    if (this.fcm === undefined) {
      const account = parseServiceAccount(this.env.FCM_SERVICE_ACCOUNT);
      this.fcm = account
        ? new Fcm(account, {
            load: () => {
              const saved = this.meta("fcm_access");
              return saved ? (JSON.parse(saved) as AccessToken) : null;
            },
            save: (token) => {
              if (token) this.setMeta("fcm_access", JSON.stringify(token));
              else this.sql.exec(`DELETE FROM meta WHERE k = 'fcm_access'`);
            },
          })
        : null;
    }
    return this.fcm;
  }
}
