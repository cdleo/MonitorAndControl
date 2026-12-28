import { runInDurableObject } from "cloudflare:test";
import { env } from "cloudflare:workers";
import { describe, expect, it } from "vitest";
import { Pc, fakeBody, newId, newIdentity, pairedPhone, phoneRequest, publish, sha256 } from "./helpers";

function mailbox(pcId: string) {
  return env.MAILBOX.get(env.MAILBOX.idFromName(pcId));
}

describe("messages from a phone to the PC", () => {
  it("reach the PC exactly as the phone signed them", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const message = { id: newId(), body: fakeBody(200) };

    const response = await phoneRequest(phone, pc.id, "POST", "messages", message);
    expect(response.status).toBe(202);
    expect(await response.json()).toEqual({ status: "queued", forwarded: true });

    const frame = await pc.next("message");
    expect(frame).toMatchObject({ id: message.id, from: phone.id });
    expect(JSON.parse(frame.raw)).toEqual(message);
    const signed = `mc1/phone\nPOST\n/v1/pcs/${pc.id}/messages\n${frame.time}\n${await sha256(frame.raw)}`;
    expect(await phone.verify(signed, frame.sig)).toBe(true);
    pc.close();
  });

  it("wait for the PC while it is away, until it confirms them", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    pc.close();
    await pc.waitClose();
    const id = newId();
    const response = await phoneRequest(phone, pc.id, "POST", "messages", { id, body: fakeBody() });
    expect(await response.json()).toEqual({ status: "queued", forwarded: false });

    const { pc: back } = await Pc.connect(pc.identity);
    expect((await back.next("message")).id).toBe(id);
    back.send({ type: "done", ids: [id] });
    back.close();
    await back.waitClose();

    const { pc: again } = await Pc.connect(pc.identity);
    await again.request({ type: "phones" }, "phones");
    expect(again.pending().filter((f) => f.type === "message")).toEqual([]);
    again.close();
  });

  it("are taken once: the same id again is a duplicate, also after the PC confirmed it", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const id = newId();
    await phoneRequest(phone, pc.id, "POST", "messages", { id, body: fakeBody() });
    await pc.next("message");
    pc.send({ type: "done", ids: [id] });
    await pc.request({ type: "phones" }, "phones");

    const again = await phoneRequest(phone, pc.id, "POST", "messages", { id, body: fakeBody() });
    expect(await again.json()).toEqual({ status: "duplicate" });
    expect(pc.pending().filter((f) => f.type === "message")).toEqual([]);
    pc.close();
  });

  it("are refused with a clock too far off, a bad signature or an unknown phone", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const message = { id: newId(), body: fakeBody() };

    const late = await phoneRequest(phone, pc.id, "POST", "messages", message, { time: Date.now() - 6 * 60_000 });
    expect(late.status).toBe(401);
    expect(await late.json()).toMatchObject({ error: "clock_skew", time: expect.any(Number) });

    const tampered = await phoneRequest(phone, pc.id, "POST", "messages", message, {
      tamper: (raw) => raw.replace(message.body, fakeBody()),
    });
    expect(await tampered.json()).toEqual({ error: "bad_signature" });

    const stranger = await newIdentity();
    const unknown = await phoneRequest(stranger, pc.id, "POST", "messages", message);
    expect(unknown.status).toBe(401);
    expect(await unknown.json()).toEqual({ error: "unknown_phone" });

    expect(pc.pending().filter((f) => f.type === "message")).toEqual([]);
    pc.close();
  });

  it("are limited to 30 per phone in 10 minutes", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    for (let i = 0; i < 30; i++) {
      const response = await phoneRequest(phone, pc.id, "POST", "messages", { id: newId(), body: fakeBody() });
      expect(response.status).toBe(202);
    }
    // Fill the current window, in case the 30 above straddled two.
    await runInDurableObject(mailbox(pc.id), (_i, state) => {
      const slot = Math.floor(Date.now() / 600_000) * 600_000;
      state.storage.sql.exec(
        `INSERT INTO rate (subject, slot, count) VALUES (?, ?, 30) ON CONFLICT (subject, slot) DO UPDATE SET count = 30`,
        `phone:${phone.id}`, slot,
      );
    });
    const refused = await phoneRequest(phone, pc.id, "POST", "messages", { id: newId(), body: fakeBody() });
    expect(refused.status).toBe(429);
    expect(await refused.json()).toEqual({ error: "rate_limited" });
    pc.close();
  });

  it("refuse bodies that are too big or not base64url", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const big = await phoneRequest(phone, pc.id, "POST", "messages", { id: newId(), body: fakeBody(8193) });
    expect(await big.json()).toEqual({ error: "bad_body" });
    const text = await phoneRequest(phone, pc.id, "POST", "messages", { id: newId(), body: "hola, papá" });
    expect(await text.json()).toEqual({ error: "bad_body" });
    const huge = await phoneRequest(phone, pc.id, "POST", "messages", { id: newId(), body: fakeBody(17_000) });
    expect(huge.status).toBe(413);
    pc.close();
  });
});

describe("messages from the PC to the phones", () => {
  it("are kept for each phone and read in order", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const other = await pairedPhone(pc);
    const stranger = await newIdentity();

    const ack = await publish(pc, [phone, other, stranger], { body: "AAAA" });
    expect(ack).toMatchObject({ stored: [phone.id, other.id], unknown: [stranger.id], pushed: [], failed: [], push: "on" });
    await publish(pc, [phone], { kind: "result", body: "BBBB" });

    const first = await (await phoneRequest(phone, pc.id, "GET", "messages")).json<any>();
    expect(first.messages.map((m: any) => [m.kind, m.body])).toEqual([["ask", "AAAA"], ["result", "BBBB"]]);
    expect(first.more).toBe(false);

    const after = await (await phoneRequest(phone, pc.id, "GET", `messages?after=${first.messages[0].seq}`)).json<any>();
    expect(after.messages.map((m: any) => m.body)).toEqual(["BBBB"]);

    const others = await (await phoneRequest(other, pc.id, "GET", "messages")).json<any>();
    expect(others.messages.map((m: any) => m.body)).toEqual(["AAAA"]);
    pc.close();
  });

  it("keep only the newest state", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    await publish(pc, [phone], { kind: "state", body: "OLD" });
    await publish(pc, [phone], { kind: "state", body: "NEW" });
    const read = await (await phoneRequest(phone, pc.id, "GET", "messages")).json<any>();
    expect(read.messages.map((m: any) => m.body)).toEqual(["NEW"]);
    pc.close();
  });

  it("are gone when their time to live is over", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const ack = await publish(pc, [phone], { ttl: 10 });
    await runInDurableObject(mailbox(pc.id), (_instance, state) => {
      state.storage.sql.exec(`UPDATE outbox SET expires_at = ? WHERE id = ?`, Date.now() - 1, ack.id);
    });
    const read = await (await phoneRequest(phone, pc.id, "GET", "messages")).json<any>();
    expect(read.messages).toEqual([]);
    pc.close();
  });

  it("are refused when malformed", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    pc.send({ type: "publish", id: newId(), kind: "ask", ttl: 5, to: { [phone.id]: fakeBody() } });
    expect((await pc.next("error")).code).toBe("bad_ttl");
    pc.send({ type: "publish", id: newId(), kind: "Ask!", to: { [phone.id]: fakeBody() } });
    expect((await pc.next("error")).code).toBe("bad_kind");
    pc.send({ type: "publish", id: newId(), kind: "ask", to: {} });
    expect((await pc.next("error")).code).toBe("bad_recipients");
    pc.send({ type: "publish", id: "x", kind: "ask", to: { [phone.id]: fakeBody() } });
    expect((await pc.next("error")).code).toBe("bad_id");
    pc.close();
  });
});

describe("removing a phone", () => {
  it("by the PC: the phone is unknown and its messages are gone", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    await publish(pc, [phone]);
    const reply = await pc.request({ type: "revoke", phone: phone.id }, "phones");
    expect(reply.phones).toEqual([]);
    const read = await phoneRequest(phone, pc.id, "GET", "messages");
    expect(read.status).toBe(401);
    const rows = await runInDurableObject(mailbox(pc.id), (_i, state) =>
      state.storage.sql.exec(`SELECT COUNT(*) AS n FROM outbox`).one().n,
    );
    expect(rows).toBe(0);
    pc.close();
  });

  it("by the phone itself: the PC is told", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const response = await phoneRequest(phone, pc.id, "DELETE", "phone");
    expect(await response.json()).toEqual({ status: "removed" });
    expect(await pc.next("phoneRemoved")).toEqual({ type: "phoneRemoved", phone: phone.id });
    pc.close();
  });
});

describe("the phone's view of the PC", () => {
  it("shows the PC online while connected and when it was last seen after", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const online = await (await phoneRequest(phone, pc.id, "GET", "status")).json<any>();
    expect(online).toMatchObject({ protocol: 1, pc: { online: true }, phone: { state: "approved", push: true } });

    pc.close();
    await pc.waitClose();
    await new Promise((r) => setTimeout(r, 50));
    const offline = await (await phoneRequest(phone, pc.id, "GET", "status")).json<any>();
    expect(offline.pc.online).toBe(false);
    expect(offline.pc.lastSeen).toBeGreaterThanOrEqual(online.pc.lastSeen);
  });

  it("lets the phone change or clear its push token", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    expect((await phoneRequest(phone, pc.id, "PUT", "token", { token: null })).status).toBe(200);
    const status = await (await phoneRequest(phone, pc.id, "GET", "status")).json<any>();
    expect(status.phone.push).toBe(false);
    expect(await (await phoneRequest(phone, pc.id, "PUT", "token", { token: "bad token" })).json()).toEqual({ error: "bad_token" });
    pc.close();
  });
});
