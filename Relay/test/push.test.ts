import { env } from "cloudflare:workers";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { pushData } from "../src/fcm";
import { Pc, fakeBody, fromB64u, pairedPhone, publish } from "./helpers";

const TOKEN_URL = "https://oauth2.googleapis.com/token";
const SEND_URL = "https://fcm.googleapis.com/v1/projects/mc-relay-test/messages:send";

interface Call {
  url: string;
  headers: Headers;
  body: string;
}

/** Stands in for Google: answers the token and send requests and records them. */
function fakeGoogle(sendStatus: (token: string, call: number) => number | [number, unknown] = () => 200) {
  const calls: Call[] = [];
  let sends = 0;
  let tokens = 0;
  const original = globalThis.fetch;
  vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
    const request = new Request(input as RequestInfo, init);
    const call = { url: request.url, headers: request.headers, body: await request.text() };
    if (request.url === TOKEN_URL) {
      calls.push(call);
      tokens++;
      return Response.json({ access_token: `access-${tokens}`, expires_in: 3599, token_type: "Bearer" });
    }
    if (request.url === SEND_URL) {
      calls.push(call);
      const token = JSON.parse(call.body).message.token as string;
      const answer = sendStatus(token, sends++);
      const [status, body] = Array.isArray(answer) ? answer : [answer, { name: "projects/mc-relay-test/messages/1" }];
      return Response.json(body, { status });
    }
    return original(input as RequestInfo, init);
  });
  return {
    calls,
    tokenCalls: () => calls.filter((c) => c.url === TOKEN_URL),
    sendCalls: () => calls.filter((c) => c.url === SEND_URL),
  };
}

async function verifyJwt(jwt: string): Promise<Record<string, unknown>> {
  const [header, claims, signature] = jwt.split(".");
  const pem = env.TEST_FCM_PUBLIC_KEY.replace(/-----(BEGIN|END) PUBLIC KEY-----/g, "").replace(/\s+/g, "");
  const key = await crypto.subtle.importKey(
    "spki",
    Uint8Array.from(atob(pem), (c) => c.charCodeAt(0)),
    { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" },
    false,
    ["verify"],
  );
  const ok = await crypto.subtle.verify("RSASSA-PKCS1-v1_5", key, fromB64u(signature), new TextEncoder().encode(`${header}.${claims}`));
  expect(ok).toBe(true);
  expect(JSON.parse(new TextDecoder().decode(fromB64u(header)))).toEqual({ alg: "RS256", typ: "JWT" });
  return JSON.parse(new TextDecoder().decode(fromB64u(claims)));
}

describe("push notifications", () => {
  beforeEach(() => vi.restoreAllMocks());
  afterEach(() => vi.restoreAllMocks());

  it("signs in to Google with the service account and sends a data-only message", async () => {
    const google = fakeGoogle();
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc, "token-A");
    const body = fakeBody(120);

    const ack = await publish(pc, [phone], { push: true, ttl: 300, body });
    expect(ack).toMatchObject({ stored: [phone.id], pushed: [phone.id], failed: [], push: "on" });

    const [tokenCall] = google.tokenCalls();
    const form = new URLSearchParams(tokenCall.body);
    expect(form.get("grant_type")).toBe("urn:ietf:params:oauth:grant-type:jwt-bearer");
    const claims = await verifyJwt(form.get("assertion")!);
    expect(claims).toMatchObject({
      iss: "relay@mc-relay-test.iam.gserviceaccount.com",
      scope: "https://www.googleapis.com/auth/firebase.messaging",
      aud: TOKEN_URL,
    });
    expect((claims.exp as number) - (claims.iat as number)).toBe(3600);

    const [send] = google.sendCalls();
    expect(send.headers.get("Authorization")).toBe("Bearer access-1");
    expect(JSON.parse(send.body)).toEqual({
      message: {
        token: "token-A",
        data: { v: "1", pc: pc.id, id: ack.id, kind: "ask", body },
        android: { priority: "high", ttl: "300s" },
      },
    });
    pc.close();
  });

  it("reuses the access token until it expires", async () => {
    const google = fakeGoogle();
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    await publish(pc, [phone], { push: true });
    await publish(pc, [phone], { push: true });
    expect(google.tokenCalls()).toHaveLength(1);
    expect(google.sendCalls()).toHaveLength(2);
    pc.close();
  });

  it("gets a new access token when Google refuses the old one", async () => {
    const google = fakeGoogle((_token, call) => (call === 0 ? 401 : 200));
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const ack = await publish(pc, [phone], { push: true });
    expect(ack.pushed).toEqual([phone.id]);
    expect(google.tokenCalls()).toHaveLength(2);
    expect(google.sendCalls().map((c) => c.headers.get("Authorization"))).toEqual(["Bearer access-1", "Bearer access-2"]);
    pc.close();
  });

  it("drops a token Google says is no longer registered, and stops pushing to it", async () => {
    const unregistered = {
      error: {
        code: 404,
        status: "NOT_FOUND",
        details: [{ "@type": "type.googleapis.com/google.firebase.fcm.v1.FcmError", errorCode: "UNREGISTERED" }],
      },
    };
    const google = fakeGoogle((token) => (token === "gone" ? [404, unregistered] : 200));
    const { pc } = await Pc.connect();
    const gone = await pairedPhone(pc, "gone");
    const fine = await pairedPhone(pc, "fine");

    const ack = await publish(pc, [gone, fine], { push: true });
    expect(ack.pushed).toEqual([fine.id]);
    expect(ack.failed).toEqual([gone.id]);
    const { phones } = await pc.request({ type: "phones" }, "phones");
    expect(phones.find((p: any) => p.id === gone.id).push).toBe(false);

    const second = await publish(pc, [gone, fine], { push: true });
    expect(second.failed).toEqual([gone.id]);
    expect(google.sendCalls().map((c) => JSON.parse(c.body).message.token).sort()).toEqual(["fine", "fine", "gone"]);
    // Both pushes of the first publish waited for the same access token.
    expect(google.tokenCalls()).toHaveLength(1);
    pc.close();
  });

  it("keeps the token when Google fails for another reason", async () => {
    fakeGoogle(() => 503);
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    const ack = await publish(pc, [phone], { push: true });
    expect(ack).toMatchObject({ stored: [phone.id], pushed: [], failed: [phone.id] });
    const { phones } = await pc.request({ type: "phones" }, "phones");
    expect(phones[0].push).toBe(true);
    pc.close();
  });

  it("sends nothing unless the PC asks for a push", async () => {
    const google = fakeGoogle();
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    await publish(pc, [phone], { kind: "state", push: false });
    expect(google.calls).toEqual([]);
    pc.close();
  });

  it("groups state pushes under one collapse key", async () => {
    const google = fakeGoogle();
    const { pc } = await Pc.connect();
    const phone = await pairedPhone(pc);
    await publish(pc, [phone], { kind: "state", push: true });
    expect(JSON.parse(google.sendCalls()[0].body).message.android.collapse_key).toBe("state");
    pc.close();
  });

  it("leaves out a body too big for FCM; the app fetches it", () => {
    const small = pushData("p".repeat(22), "i".repeat(22), "ask", "A".repeat(3000));
    expect(small.body).toHaveLength(3000);
    const big = pushData("p".repeat(22), "i".repeat(22), "ask", "A".repeat(4000));
    expect(big).toEqual({ v: "1", pc: "p".repeat(22), id: "i".repeat(22), kind: "ask" });
  });
});
