import { evictDurableObject } from "cloudflare:test";
import { env } from "cloudflare:workers";
import { describe, expect, it } from "vitest";
import { Pc, newIdentity, relayFetch } from "./helpers";

describe("the PC's connection", () => {
  it("answers the health check", async () => {
    const response = await relayFetch("/v1/health");
    expect(response.status).toBe(200);
    expect(await response.json()).toEqual({ ok: true, protocol: 1 });
  });

  it("registers a new PC on its first signed hello", async () => {
    const { pc, ready } = await Pc.connect();
    expect(ready).toMatchObject({ protocol: 1, pc: pc.id, push: "on", pairing: { open: false }, phones: [] });
    pc.close();
  });

  it("refuses a key that is not the PC's id", async () => {
    const pc = await newIdentity();
    const other = await newIdentity();
    const response = await relayFetch(`/v1/pcs/${pc.id}/socket?key=${other.spki}`, { headers: { Upgrade: "websocket" } });
    expect(response.status).toBe(403);
    expect(await response.json()).toEqual({ error: "key_mismatch" });
  });

  it("refuses a plain request to the socket address", async () => {
    const pc = await newIdentity();
    const response = await relayFetch(`/v1/pcs/${pc.id}/socket?key=${pc.spki}`);
    expect(response.status).toBe(426);
  });

  it("closes the socket when the hello is not signed by the PC's key", async () => {
    const identity = await newIdentity();
    const intruder = await newIdentity();
    const pc = await Pc.open(identity);
    const challenge = await pc.next("challenge");
    pc.send({ type: "hello", sig: await intruder.sign(`mc1/pc-hello\n${identity.id}\n${challenge.nonce}`) });
    expect(await pc.waitClose()).toMatchObject({ code: 4003, reason: "bad_signature" });
  });

  it("closes the socket when the hello signs another challenge", async () => {
    const identity = await newIdentity();
    const pc = await Pc.open(identity);
    await pc.next("challenge");
    pc.send({ type: "hello", sig: await identity.sign(`mc1/pc-hello\n${identity.id}\nsomething-else`) });
    expect(await pc.waitClose()).toMatchObject({ code: 4003 });
  });

  it("does not register a PC whose hello failed", async () => {
    const identity = await newIdentity();
    const pc = await Pc.open(identity);
    await pc.next("challenge");
    pc.send({ type: "publish" });
    expect(await pc.waitClose()).toMatchObject({ code: 4001, reason: "hello_expected" });
    const phone = await newIdentity();
    const response = await relayFetch(`/v1/pcs/${identity.id}/status`, {
      headers: { "MC-Phone": phone.id, "MC-Time": String(Date.now()), "MC-Signature": "x" },
    });
    expect(response.status).toBe(404);
    expect(await response.json()).toEqual({ error: "unknown_pc" });
  });

  it("keeps one connection per PC: the newest replaces the older", async () => {
    const { pc: first } = await Pc.connect();
    const { pc: second } = await Pc.connect(first.identity);
    expect(await first.waitClose()).toMatchObject({ code: 4000, reason: "replaced" });
    const reply = await second.request({ type: "phones", ref: "r1" }, "phones");
    expect(reply).toMatchObject({ ref: "r1", phones: [] });
    second.close();
  });

  it("keeps working after the mailbox hibernates", async () => {
    const { pc } = await Pc.connect();
    await evictDurableObject(env.MAILBOX.get(env.MAILBOX.idFromName(pc.id)));
    const reply = await pc.request({ type: "phones", ref: "after" }, "phones");
    expect(reply.ref).toBe("after");
    pc.close();
  });

  it("answers ping without the mailbox's code", async () => {
    const { pc } = await Pc.connect();
    const pong = new Promise<string>((resolve) =>
      pc.ws.addEventListener("message", (e) => e.data === "pong" && resolve(e.data as string)),
    );
    pc.ws.send("ping");
    expect(await pong).toBe("pong");
    pc.close();
  });

  it("reports frames it does not know", async () => {
    const { pc } = await Pc.connect();
    expect(await pc.request({ type: "dance", ref: "x" }, "error")).toEqual({ type: "error", code: "unknown_type", ref: "x" });
    pc.send({ type: "done", ids: ["not an id"] });
    expect((await pc.next("error")).code).toBe("bad_ids");
    pc.close();
  });

  it("refuses unknown paths and methods", async () => {
    expect((await relayFetch("/")).status).toBe(404);
    expect((await relayFetch("/v1/pcs/short/status")).status).toBe(404);
    const pc = await newIdentity();
    expect((await relayFetch(`/v1/pcs/${pc.id}/status`, { method: "POST" })).status).toBe(405);
  });
});
