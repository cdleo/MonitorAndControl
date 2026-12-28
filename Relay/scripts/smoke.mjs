#!/usr/bin/env node
// Checks a running relay end to end with a throwaway PC and phone (no Firebase push):
//   node scripts/smoke.mjs https://mc-relay.<your-subdomain>.workers.dev
//   node scripts/smoke.mjs                  (a local `npx wrangler dev`, http://127.0.0.1:8787)
// It leaves a registered PC with no phones in the relay: a few rows, which the relay never shows to anyone.

const base = (process.argv[2] ?? "http://127.0.0.1:8787").replace(/\/+$/, "");
const encoder = new TextEncoder();

const b64u = (bytes) => Buffer.from(bytes).toString("base64url");
const sha256 = async (data) => b64u(await crypto.subtle.digest("SHA-256", typeof data === "string" ? encoder.encode(data) : data));
const newId = (n = 16) => b64u(crypto.getRandomValues(new Uint8Array(n)));

async function identity() {
  const pair = await crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, true, ["sign", "verify"]);
  const spki = new Uint8Array(await crypto.subtle.exportKey("spki", pair.publicKey));
  return {
    id: b64u(new Uint8Array(await crypto.subtle.digest("SHA-256", spki)).slice(0, 16)),
    spki: b64u(spki),
    sign: async (text) => b64u(await crypto.subtle.sign({ name: "ECDSA", hash: "SHA-256" }, pair.privateKey, encoder.encode(text))),
    verify: (text, sig) =>
      crypto.subtle.verify({ name: "ECDSA", hash: "SHA-256" }, pair.publicKey, Buffer.from(sig, "base64url"), encoder.encode(text)),
  };
}

function step(text) {
  console.log(`ok  ${text}`);
}

function fail(text) {
  console.error(`FAILED  ${text}`);
  process.exit(1);
}

function connect(pc) {
  const url = `${base.replace(/^http/, "ws")}/v1/pcs/${pc.id}/socket?key=${pc.spki}`;
  const ws = new WebSocket(url);
  const queue = [];
  const waiters = [];
  ws.addEventListener("message", (event) => {
    if (event.data === "pong") return;
    const frame = JSON.parse(event.data);
    const i = waiters.findIndex((w) => w.type === frame.type);
    if (i >= 0) waiters.splice(i, 1)[0].resolve(frame);
    else queue.push(frame);
  });
  const next = (type, ms = 10_000) => {
    const i = queue.findIndex((f) => f.type === type);
    if (i >= 0) return Promise.resolve(queue.splice(i, 1)[0]);
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error(`no ${type} within ${ms} ms`)), ms);
      waiters.push({ type, resolve: (f) => (clearTimeout(timer), resolve(f)) });
    });
  };
  const opened = new Promise((resolve, reject) => {
    ws.addEventListener("open", resolve, { once: true });
    ws.addEventListener("error", () => reject(new Error(`cannot open ${url}`)), { once: true });
  });
  return { ws, next, opened, send: (frame) => ws.send(JSON.stringify(frame)) };
}

async function phoneRequest(phone, pcId, method, action, body) {
  const target = `/v1/pcs/${pcId}/${action}`;
  const raw = body === undefined ? "" : JSON.stringify(body);
  const time = String(Date.now());
  const sig = await phone.sign(`mc1/phone\n${method}\n${target}\n${time}\n${await sha256(raw)}`);
  const response = await fetch(base + target, {
    method,
    headers: { "MC-Phone": phone.id, "MC-Time": time, "MC-Signature": sig, ...(raw ? { "Content-Type": "application/json" } : {}) },
    body: raw || undefined,
  });
  return { status: response.status, body: await response.json() };
}

try {
  const health = await fetch(`${base}/v1/health`);
  const healthBody = await health.json();
  if (!health.ok || healthBody.protocol !== 1) fail(`health: ${health.status} ${JSON.stringify(healthBody)}`);
  step(`relay answers at ${base}`);

  const pc = await identity();
  const socket = connect(pc);
  await socket.opened;
  const challenge = await socket.next("challenge");
  socket.send({ type: "hello", sig: await pc.sign(`mc1/pc-hello\n${pc.id}\n${challenge.nonce}`) });
  const ready = await socket.next("ready");
  step(`PC registered and connected (pushes ${ready.push})`);

  const code = newId(32);
  socket.send({ type: "pairing", open: true, minutes: 5, codeHash: await sha256(code) });
  await socket.next("pairing");
  const phone = await identity();
  const pair = await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, agree: phone.spki, id: newId(), code, body: newId(48) });
  if (pair.status !== 202) fail(`pair: ${pair.status} ${JSON.stringify(pair.body)}`);
  const request = await socket.next("pairRequest");
  const pairText = `mc1/phone\nPOST\n/v1/pcs/${pc.id}/pair\n${request.time}\n${await sha256(request.raw)}`;
  if (!(await phone.verify(pairText, request.sig))) fail("the PC got a pair request whose signature does not check");
  socket.send({ type: "approve", phone: phone.id });
  const phones = await socket.next("phones");
  if (phones.phones[0]?.state !== "approved") fail(`approve: ${JSON.stringify(phones)}`);
  socket.send({ type: "pairing", open: false });
  step("phone paired and approved");

  const messageId = newId();
  const sent = await phoneRequest(phone, pc.id, "POST", "messages", { id: messageId, body: newId(48) });
  if (sent.status !== 202 || !sent.body.forwarded) fail(`phone message: ${sent.status} ${JSON.stringify(sent.body)}`);
  const message = await socket.next("message");
  const messageText = `mc1/phone\nPOST\n/v1/pcs/${pc.id}/messages\n${message.time}\n${await sha256(message.raw)}`;
  if (message.id !== messageId || !(await phone.verify(messageText, message.sig))) fail("the PC got a different message");
  socket.send({ type: "done", ids: [messageId] });
  step("phone to PC: message delivered with a valid signature");

  const publishId = newId();
  const body = newId(48);
  socket.send({ type: "publish", id: publishId, kind: "result", ttl: 60, push: false, to: { [phone.id]: body } });
  const ack = await socket.next("ack");
  if (ack.stored?.[0] !== phone.id) fail(`publish: ${JSON.stringify(ack)}`);
  const read = await phoneRequest(phone, pc.id, "GET", "messages");
  if (read.body.messages?.[0]?.body !== body) fail(`read: ${JSON.stringify(read.body)}`);
  step("PC to phone: message stored and read");

  const status = await phoneRequest(phone, pc.id, "GET", "status");
  if (!status.body.pc?.online) fail(`status: ${JSON.stringify(status.body)}`);
  step("phone sees the PC online");

  socket.send({ type: "revoke", phone: phone.id });
  await socket.next("phones");
  const after = await phoneRequest(phone, pc.id, "GET", "status");
  if (after.status !== 401) fail(`after revoke: ${after.status}`);
  step("phone removed; the relay refuses it now");
  socket.ws.close(1000, "smoke test done");
  console.log("All checks passed.");
} catch (error) {
  fail(error instanceof Error ? error.message : String(error));
}
