# Relay protocol, version 1

The relay passes short messages between a Monitor & Control PC and the parents' phones. Each PC has a mailbox on
the relay; the PC keeps one WebSocket open to it and the phones use HTTPS. The relay checks signatures and passes
messages on. Each message is encrypted between the PC and one phone, so the relay cannot read it.

What the relay can see is PC and phone ids, public keys, push tokens, the time and size of each message, and
whether the PC is connected.

`src/protocol.ts` holds the same limits and signed texts in code. The tests in `test/` check this format.

## 1. Encodings

| Item | Format |
| --- | --- |
| Bytes in JSON, headers and URLs | base64url without padding ("b64u") |
| Public key | P-256 SubjectPublicKeyInfo (DER), in b64u |
| Signature | ECDSA P-256 with SHA-256, IEEE P1363 form (r ‖ s, 64 bytes), in b64u. Android's `Signature` gives DER: convert it. |
| PC id, phone id | the first 16 bytes of SHA-256 of the signing public key (DER), in b64u: 22 characters |
| Message id | 16 random bytes in b64u: 22 characters |
| Time | milliseconds since 1970-01-01 UTC. In headers and in `time` fields: a decimal string |
| Encrypted body | b64u, 1 to 8192 characters (section 8 says what is inside) |

Each PC and each phone has two P-256 key pairs: a **signing** key (ECDSA), whose public key is its id, and an
**agreement** key (ECDH) for the encryption in section 8. The relay only ever sees signing keys.

## 2. The PC's connection

```
GET wss://<relay>/v1/pcs/{pcId}/socket?key={PC signing public key}
```

1. The relay answers with `{"type":"challenge","protocol":1,"nonce":"<32 bytes b64u>","time":<ms>}`.
2. Within 30 seconds the PC sends `{"type":"hello","sig":"<signature>"}`. It signs this text, in UTF-8:

   ```
   mc1/pc-hello\n{pcId}\n{nonce}
   ```

3. The relay answers `ready`. The first good hello registers the PC; the mailbox keeps that key for good.

```json
{"type":"ready","protocol":1,"pc":"<pcId>","time":1767000000000,"push":"on",
 "pairing":{"open":false,"until":null},"phones":[<phone>, ...]}
```

`<phone>` is `{"id","key","state":"pending"|"approved","createdAt","approvedAt","lastSeen","push":true|false}`.
`push` says whether the relay has a push token for that phone. `push` in `ready` says whether the relay can send
pushes at all (`"off"`: no Firebase key configured).

After `ready` the relay sends what came while the PC was away: one `pairRequest` per phone waiting for approval
and one `message` per message not yet confirmed (section 3).

**Keeping the connection.** The PC sends the text `ping` every 4 minutes. The relay answers `pong` without
waking the mailbox. The PC counts as online while its connection showed activity in the last 10 minutes. WebSocket
protocol pings also keep the connection open, at no cost; the relay cannot see them.

**One connection per PC.** A new connection that says hello closes the older one with code `4000`.

| Close code | Reason |
| --- | --- |
| 4000 `replaced` | Another connection of this PC said hello |
| 4001 `hello_expected`, `hello_timeout` | No valid hello, or not within 30 seconds |
| 4003 `bad_signature` | The hello is not signed by the key in the URL |
| 1003, 1009 | Binary frame; frame over 131,072 characters |

If the PC's key does not match `pcId`, or is not the registered one, the relay answers `403 key_mismatch` and does
not open the socket.

## 3. Frames from the PC

Every frame is a JSON object with `type`. A frame may carry `ref` (up to 64 characters), which the reply repeats.
Errors come back as `{"type":"error","code":"...","ref":"..."}`.

| Frame | Fields | Reply |
| --- | --- | --- |
| `publish` | `id`, `kind`, `to`: {phoneId: body, ...} (1 to 10), `ttl` seconds (10 to 86,400; default 1,800), `push`: true\|false | `ack` |
| `done` | `ids`: ids of messages received (up to 100) | none |
| `pairing` | `open`: true, `minutes` (1 to 15; default 10), `codeHash` · or `open`: false | `pairing` {`open`, `until`} |
| `approve` | `phone` | `phones` |
| `reject` | `phone` (waiting for approval) | `phones` |
| `revoke` | `phone` | `phones` |
| `phones` | — | `phones` {`phones`: [<phone>, ...]} |

**publish.** `kind` is lowercase letters, digits and `-`, up to 24 characters (section 8). The relay keeps the
message for each phone until its `ttl` is over. For kind `state` it keeps only the newest. With `push: true` it
also sends a push to each phone that has a token (section 6). The reply:

```json
{"type":"ack","id":"<id>","stored":[phoneIds],"unknown":[phoneIds],"pushed":[phoneIds],"failed":[phoneIds],"push":"on"}
```

`unknown` lists phones that are not approved. The message is not stored for them. `failed` lists pushes that did
not go out. When Google says the token is no longer registered, the relay drops it.

**done.** The PC confirms each `message` once it has handled it. Until then the relay sends it again after every
new hello, for up to 30 minutes.

**revoke** removes a phone and everything waiting for it. **reject** removes a phone that is waiting for approval.

## 4. Frames to the PC

| Frame | When | Fields |
| --- | --- | --- |
| `message` | A phone sent a message (section 5) | `id`, `from` (phone id), `time`, `raw`, `sig` |
| `pairRequest` | A phone asked to pair | `phone`, `time`, `raw`, `sig` |
| `phoneRemoved` | A phone removed itself | `phone` |

`raw` is the phone's request body exactly as received, and `time` and `sig` are its `MC-Time` and `MC-Signature`
headers. The PC must check the signature itself (section 5) with the phone's key from its own list. For a
`pairRequest` the key is the one in `raw`; then it also checks that the key's id is `phone`. It must not trust the
relay's word that a message came from a phone.

## 5. Requests from a phone

```
https://<relay>/v1/pcs/{pcId}/{action}
```

Every request carries three headers:

| Header | Value |
| --- | --- |
| `MC-Phone` | the phone's id |
| `MC-Time` | the phone's clock, in ms |
| `MC-Signature` | signature of the text below |

```
mc1/phone\n{METHOD}\n{path and query, exactly as sent}\n{MC-Time}\n{b64u(SHA-256(body bytes))}
```

A request without a body hashes no bytes. The relay refuses a time more than 5 minutes away from its own
(`401 clock_skew`, with the relay's `time` so the phone can correct). Bodies are JSON in UTF-8, up to 16,384 bytes.

| Request | Body | Answer |
| --- | --- | --- |
| `POST pair` | `key` (signing key), `agree` (agreement key), `id`, `code`, `token` (FCM, optional), `body` | `202 {"status":"pending"}` · `200 {"status":"approved"}` if already approved |
| `GET status` | — | `200 {"protocol":1,"time","pc":{"online","lastSeen"},"phone":{"state","push"}}` |
| `POST messages` | `id`, `body` | `202 {"status":"queued","forwarded":true\|false}` · `202 {"status":"duplicate"}` |
| `GET messages?after={seq}` | — | `200 {"messages":[{"seq","id","kind","at","expires","body"}],"next","more"}` |
| `PUT token` | `token`: string or null | `200 {"status":"ok"}` |
| `DELETE phone` | — | `200 {"status":"removed"}` |

- **pair** is the one request signed with a key the relay does not know yet: the key in the body. It works only
  while the PC has pairing open and only with the QR's `code`. The relay ignores `agree` and `id`; the PC reads
  them from `raw`. A phone waiting for approval may use `status`, `token` and `phone`.
- **messages (POST)**: `forwarded: true` means the relay passed it to the PC's connection. A message `id` is
  taken once; send the same id again to retry safely. A phone may send 30 messages in 10 minutes.
- **messages (GET)** returns up to 50 messages in order. Ask again with `after` = `next` while `more` is true.
  Messages disappear when their `ttl` is over, not when they are read.

| Error | Meaning |
| --- | --- |
| `401 bad_auth`, `bad_signature`, `clock_skew`, `unknown_phone` | Headers missing or wrong |
| `403 pairing_closed`, `bad_code`, `not_approved` | Pairing not open or wrong code; phone not yet approved |
| `404 unknown_pc` | No PC registered with this id |
| `409 too_many_pending`, `too_many_phones` | 5 phones waiting, or 10 approved |
| `413 too_large`, `429 rate_limited` | Body too large; too many messages |
| `400 bad_json`, `bad_key`, `bad_body`, `bad_id`, `bad_token`, `bad_cursor`, `key_mismatch` | Malformed request |

## 6. Pushes

With `push: true` the relay sends each phone a data-only FCM message with high priority:

```json
{"v":"1","pc":"<pcId>","id":"<message id>","kind":"ask","body":"<body>"}
```

`body` is left out when it would not fit in FCM's 4,096 bytes; the app then reads it with `GET messages`. The
push's time to live is the message's `ttl`. Pushes of kind `state` share the collapse key `state`.

The app must show a notification for each push it gets. Otherwise Android may lower its priority.

## 7. Pairing

1. In the dashboard at the PC (administrator session only) the parent opens **Link a phone**.
2. The PC creates `code` and `secret` (32 random bytes each). It sends
   `{"type":"pairing","open":true,"minutes":10,"codeHash":"<b64u SHA-256 of code>"}` and shows a QR with:

   ```
   mc1:<b64u of the UTF-8 JSON {"v":1,"relay":"https://...","pc":pcId,"sign":<PC signing key>,
        "agree":<PC agreement key>,"code":<b64u>,"secret":<b64u>,"name":"<PC name>"}>
   ```

3. The app creates its two key pairs in the Android Keystore and sends `POST pair` with a new `id`. `body` is
   encrypted for the PC (section 8, label `pair`). It holds `{"name":"<phone name>","mac":"<b64u>"}`, where `mac` is
   HMAC-SHA256 with key `secret` of `mc1/pair\n{pcId}\n{phone signing key}\n{phone agreement key}`.
4. The PC gets `pairRequest` and checks the signature, the key and `mac`. The relay never sees `secret`, so `mac`
   proves the phone scanned this QR. The dashboard shows the phone's name and a 6-digit check code on the PC and
   on the phone: the first 4 bytes of SHA-256 of `{PC signing key}\n{phone signing key}`, as a number modulo
   1,000,000. The parent approves only if both show the same digits.
5. The PC sends `approve`, closes pairing (`open: false`) and publishes a message of kind `paired` to the phone.

## 8. Encryption between the PC and a phone (the relay does not check this)

Used by the PC from version 1.17.0 and by the first version of the app.

- **Shared secret:** ECDH P-256 between one side's agreement key and the other's: the 32-byte x-coordinate.
  The phone's agreement key stays in the Android Keystore (`PURPOSE_AGREE_KEY`, Android 12 and later).
- **Key per message:** HKDF-SHA256 with that secret, salt = the message id's 16 bytes, and
  info = `mc1/{label}\n{pcId}\n{phoneId}`, for 32 bytes.
- **Cipher:** AES-256-GCM with a random 12-byte nonce and associated data `mc1/{label}\n{id}`.
  The body is `b64u(nonce ‖ ciphertext ‖ 16-byte tag)`.
- **Labels:** `pc/{kind}` for what the PC publishes (for example `pc/ask`), `phone` for what a phone sends, and
  `pair` for the body of `POST pair`, whose id is the request's `id` field.

Only the PC and that phone can derive the key, so a body that decrypts came from the other side. A phone's message
is also signed (section 5). The PC drops a phone message whose `id` it has already handled.

**Kinds.** The PC publishes `ask` (the child asks for more time), `result` (what happened with an answer),
`state` (time left, online) and `paired`. The JSON inside each body is defined with the PC side in version 1.17.0.

## 9. Limits

| Limit | Value |
| --- | --- |
| Encrypted body | 8,192 b64u characters |
| Phone request body | 16,384 bytes |
| PC frame | 131,072 characters |
| Approved phones per PC | 10 |
| Phones waiting for approval | 5; each forgotten after 1 hour |
| Pairing window | up to 15 minutes |
| Phone clock difference | 5 minutes |
| Phone messages kept for the PC | 30 minutes, or until the PC confirms them |
| PC messages kept for the phones | their `ttl`, at most 24 hours; at most 500 per PC |
| Messages from one phone | 30 in 10 minutes |
| Messages published by the PC | 600 an hour |
