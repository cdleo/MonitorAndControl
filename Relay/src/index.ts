// Entry point of the relay Worker: sends each PC's requests to that PC's mailbox. See PROTOCOL.md.

import { PROTOCOL_VERSION } from "./protocol";

export { Mailbox } from "./mailbox";

const PC_PATH_RE = /^\/v1\/pcs\/([A-Za-z0-9_-]{22})\/[a-z]+$/;

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json", "Cache-Control": "no-store" },
  });
}

export default {
  async fetch(request, env): Promise<Response> {
    const url = new URL(request.url);
    if (url.pathname === "/v1/health") {
      return request.method === "GET" ? json(200, { ok: true, protocol: PROTOCOL_VERSION }) : json(405, { error: "method_not_allowed" });
    }
    const match = PC_PATH_RE.exec(url.pathname);
    if (!match) return json(404, { error: "not_found" });
    const mailbox = env.MAILBOX.get(env.MAILBOX.idFromName(match[1]));
    return mailbox.fetch(request);
  },
} satisfies ExportedHandler<Env>;
