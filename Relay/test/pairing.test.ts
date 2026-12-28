import { describe, expect, it } from "vitest";
import { Pc, fakeBody, newId, newIdentity, pairedPhone, phoneRequest, sha256 } from "./helpers";

describe("pairing a phone", () => {
  it("goes from the QR to a phone the PC approved", async () => {
    const { pc } = await Pc.connect();
    const phone = await newIdentity();
    const code = await pc.openPairing(10);
    const body = { key: phone.spki, code, token: "fcm-token-1", body: fakeBody() };

    const response = await phoneRequest(phone, pc.id, "POST", "pair", body);
    expect(response.status).toBe(202);
    expect(await response.json()).toEqual({ status: "pending" });

    // The PC gets the request as the phone signed it, so it can check the signature itself.
    const request = await pc.next("pairRequest");
    expect(request.phone).toBe(phone.id);
    expect(JSON.parse(request.raw)).toEqual(body);
    const signed = `mc1/phone\nPOST\n/v1/pcs/${pc.id}/pair\n${request.time}\n${await sha256(request.raw)}`;
    expect(await phone.verify(signed, request.sig)).toBe(true);

    const pending = await phoneRequest(phone, pc.id, "GET", "status");
    expect(await pending.json()).toMatchObject({ phone: { state: "pending", push: true }, pc: { online: true } });

    const phones = await pc.request({ type: "approve", phone: phone.id, ref: "a" }, "phones");
    expect(phones.phones).toEqual([
      expect.objectContaining({ id: phone.id, key: phone.spki, state: "approved", push: true }),
    ]);
    const approved = await phoneRequest(phone, pc.id, "GET", "status");
    expect(await approved.json()).toMatchObject({ phone: { state: "approved" } });
    pc.close();
  });

  it("refuses a phone while pairing is closed", async () => {
    const { pc } = await Pc.connect();
    const phone = await newIdentity();
    const response = await phoneRequest(phone, pc.id, "POST", "pair", {
      key: phone.spki,
      code: newId(32),
      body: fakeBody(),
    });
    expect(response.status).toBe(403);
    expect(await response.json()).toEqual({ error: "pairing_closed" });
    pc.close();
  });

  it("refuses a code that is not the QR's", async () => {
    const { pc } = await Pc.connect();
    await pc.openPairing();
    const phone = await newIdentity();
    const response = await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, code: newId(32), body: fakeBody() });
    expect(response.status).toBe(403);
    expect(await response.json()).toEqual({ error: "bad_code" });
    expect(pc.pending().filter((f) => f.type === "pairRequest")).toEqual([]);
    pc.close();
  });

  it("refuses a key that is not the phone's id or a request not signed with it", async () => {
    const { pc } = await Pc.connect();
    const code = await pc.openPairing();
    const phone = await newIdentity();
    const other = await newIdentity();

    const wrongId = await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, code, body: fakeBody() }, { claimId: other.id });
    expect(await wrongId.json()).toEqual({ error: "key_mismatch" });

    const tampered = await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, code, body: fakeBody() }, {
      tamper: (raw) => raw.replace(/"body":"[^"]+"/, `"body":"${fakeBody()}"`),
    });
    expect(tampered.status).toBe(401);
    expect(await tampered.json()).toEqual({ error: "bad_signature" });
    pc.close();
  });

  it("closes pairing when the PC asks, or when its time is up", async () => {
    const { pc } = await Pc.connect();
    const code = await pc.openPairing();
    expect(await pc.request({ type: "pairing", open: false }, "pairing")).toMatchObject({ open: false });
    const phone = await newIdentity();
    const response = await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, code, body: fakeBody() });
    expect(await response.json()).toEqual({ error: "pairing_closed" });

    const tooLong = await pc.request({ type: "pairing", open: true, minutes: 16, codeHash: await sha256(code) }, "error");
    expect(tooLong.code).toBe("bad_minutes");
    pc.close();
  });

  it("passes on requests that came while the PC was away", async () => {
    const { pc } = await Pc.connect();
    const code = await pc.openPairing();
    pc.close();
    await pc.waitClose();
    const phone = await newIdentity();
    const response = await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, code, body: fakeBody() });
    expect(response.status).toBe(202);

    const { pc: back, ready } = await Pc.connect(pc.identity);
    expect(ready.phones).toEqual([expect.objectContaining({ id: phone.id, state: "pending", push: false })]);
    expect((await back.next("pairRequest")).phone).toBe(phone.id);
    back.close();
  });

  it("forgets a phone the PC rejects", async () => {
    const { pc } = await Pc.connect();
    const code = await pc.openPairing();
    const phone = await newIdentity();
    await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, code, body: fakeBody() });
    await pc.next("pairRequest");
    const reply = await pc.request({ type: "reject", phone: phone.id }, "phones");
    expect(reply.phones).toEqual([]);
    const status = await phoneRequest(phone, pc.id, "GET", "status");
    expect(status.status).toBe(401);
    expect(await status.json()).toEqual({ error: "unknown_phone" });
    pc.close();
  });

  it("does not let a phone waiting for approval send messages", async () => {
    const { pc } = await Pc.connect();
    const code = await pc.openPairing();
    const phone = await newIdentity();
    await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, code, body: fakeBody() });
    const response = await phoneRequest(phone, pc.id, "POST", "messages", { id: newId(), body: fakeBody() });
    expect(response.status).toBe(403);
    expect(await response.json()).toEqual({ error: "not_approved" });
    pc.close();
  });

  it("holds at most 5 phones waiting for approval", async () => {
    const { pc } = await Pc.connect();
    const code = await pc.openPairing();
    for (let i = 0; i < 5; i++) {
      const phone = await newIdentity();
      expect((await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, code, body: fakeBody() })).status).toBe(202);
    }
    const sixth = await newIdentity();
    const response = await phoneRequest(sixth, pc.id, "POST", "pair", { key: sixth.spki, code, body: fakeBody() });
    expect(response.status).toBe(409);
    expect(await response.json()).toEqual({ error: "too_many_pending" });
    pc.close();
  });

  it("lets an approved phone pair again to change its push token", async () => {
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const code = await pc.openPairing();
    const response = await phoneRequest(phone, pc.id, "POST", "pair", { key: phone.spki, code, token: "new", body: fakeBody() });
    expect(response.status).toBe(200);
    expect(await response.json()).toEqual({ status: "approved" });
    expect(pc.pending().some((f) => f.type === "pairRequest")).toBe(false);
    pc.close();
  });
});
