# Relay for the phone app

A Cloudflare Worker that carries messages between Monitor & Control PCs and the parents' phones, so a parent can
answer a request for more time from anywhere, without a VPN. Each PC has a mailbox (a Durable Object) that the
PC keeps a WebSocket open to; phones use HTTPS, and pushes go through Firebase Cloud Messaging (FCM).

The relay checks signatures and passes messages on. Each message is encrypted between the PC and one phone, so the
relay cannot read it. [PROTOCOL.md](PROTOCOL.md) describes the format the PC and the app use.

Status: the relay is ready. The PC side comes in version 1.17.0 and the Android app after it, so nothing uses the
relay yet.

## What the relay keeps

| Data | How long |
| --- | --- |
| PC id and its public key | while the PC is registered |
| Each phone's id, public key and FCM token | until the PC or the phone removes it; a phone never approved, 1 hour |
| Messages for the phones (encrypted) | their time to live: 30 minutes by default, at most 24 hours |
| Messages for the PC (encrypted) | until the PC confirms them, at most 30 minutes; then only the id, for 15 minutes |
| When the PC was last connected | while the PC is registered |
| Request counts for the limits | 2 hours |

Request logs are off (`observability` in `wrangler.jsonc`), so Cloudflare keeps no log of the ids.

## What the free plans cover

On [Workers Free](https://developers.cloudflare.com/workers/platform/pricing/) the relay gets 100,000 requests a
day, and its [Durable Objects](https://developers.cloudflare.com/durable-objects/platform/pricing/) 100,000
requests, 13,000 GB-s and 100,000 rows written a day, with 5 GB stored. FCM costs nothing on every Firebase plan,
including the free Spark plan. Over a daily limit, requests fail until 00:00 UTC.

Each PC's connection costs one request when it opens. Messages the relay sends are free; messages it receives count
as one request per 20. The PC's `ping` is answered without waking the mailbox. One family uses a few dozen requests
a day, so the free plan is far from its limits. Someone who wanted to could use up the daily requests on purpose;
a rate-limiting rule in Cloudflare would then help.

## Setting it up

You need a Cloudflare account and a Google account, both free, and Node.js 22.19 or later on the PC you deploy from.

**1. Cloudflare.** In this folder:

```powershell
npm ci
npx wrangler login      # opens the browser to allow Wrangler into your Cloudflare account
npx wrangler deploy
```

The first deploy asks you to choose a `workers.dev` subdomain. The relay's address is then
`https://mc-relay.<subdomain>.workers.dev`.

**2. Firebase**, for the pushes:

1. At [console.firebase.google.com](https://console.firebase.google.com) create a project. Google Analytics is not
   needed. The project stays on the free Spark plan.
2. **Project settings > Cloud Messaging**: check that **Firebase Cloud Messaging API (V1)** is enabled.
3. **Project settings > Service accounts > Generate new private key** downloads a JSON key. Keep it out of this
   repository: it lets anyone send pushes in your project's name.
4. Give the key to the relay as a secret, then delete the file or keep it somewhere safe:

   ```powershell
   Get-Content C:\path\to\key.json -Raw | npx wrangler secret put FCM_SERVICE_ACCOUNT
   ```

The Android app will need the same Firebase project (its `google-services.json`); that comes with the app.

**3. Check it.** From this folder:

```powershell
node scripts/smoke.mjs https://mc-relay.<subdomain>.workers.dev
```

It registers a throwaway PC, pairs and removes a throwaway phone, and sends a message each way. It ends with
"All checks passed." It does not send a push. The throwaway PC stays in the relay, with no phones.

To update the relay after a change, run `npx wrangler deploy` again. A deploy closes the PCs' connections; they
connect again.

## Developing

```powershell
npm test               # tests in the Workers runtime (Vitest)
npm run typecheck
npx wrangler dev       # the relay at http://127.0.0.1:8787; then: node scripts/smoke.mjs
```

The tests use a throwaway service account and a stand-in for Google, so they need no Firebase project. After a
change to `wrangler.jsonc`, run `npm run types`.

| File | Contents |
| --- | --- |
| `src/index.ts` | Entry point: sends each request to the PC's mailbox |
| `src/mailbox.ts` | The mailbox: PC connection, phone requests, storage |
| `src/fcm.ts` | Pushes: service account sign-in and FCM HTTP v1 |
| `src/crypto.ts` | base64url, ids, signature checks |
| `src/protocol.ts` | Limits and the signed texts |
| `test/` | Tests; `helpers.ts` plays the PC and the phones |
| `scripts/smoke.mjs` | End-to-end check of a running relay |
