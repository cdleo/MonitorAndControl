// Wire format shared with the PC (GameHost) and the Android app. PROTOCOL.md is the description for both;
// keep the two in step.

export const PROTOCOL_VERSION = 1;

const MINUTE = 60_000;

export const LIMITS = {
  /** One encrypted body, in base64url characters. */
  bodyChars: 8192,
  /** One WebSocket frame from the PC, in characters. */
  frameChars: 131_072,
  /** One HTTP request body from a phone, in bytes. */
  requestBytes: 16_384,
  /** Approved phones per PC. */
  phones: 10,
  /** Phones waiting for the parent's confirmation per PC. */
  pending: 5,
  /** A phone waiting for confirmation is forgotten after this long. */
  pendingMs: 60 * MINUTE,
  /** Longest pairing window the PC may open, in minutes. */
  pairingMaxMinutes: 15,
  /** How far a phone's clock may be from the relay's. */
  clockSkewMs: 5 * MINUTE,
  /** A message from a phone the PC has not received is dropped after this long. */
  inboxMs: 30 * MINUTE,
  /** Ids of messages the PC has received are kept this long to refuse a replay. More than twice clockSkewMs. */
  seenMs: 15 * MINUTE,
  /** Time to live of a message for the phones, in seconds. */
  ttlDefaultSeconds: 30 * 60,
  ttlMinSeconds: 10,
  ttlMaxSeconds: 24 * 60 * 60,
  /** Messages for the phones kept per PC; the oldest go first. */
  outboxRows: 500,
  /** Messages one phone may send in 10 minutes. */
  phoneSendsPer10Minutes: 30,
  /** Messages the PC may publish in an hour. */
  pcPublishesPerHour: 600,
  /** Ids per "done" frame. */
  doneIds: 100,
  /** The PC must answer the challenge within this time. */
  helloMs: 30_000,
  /** Sockets still waiting for the PC's answer to the challenge. */
  unansweredSockets: 3,
  /** The PC counts as online while its connection showed activity within this time ("ping" every 4 minutes). */
  onlineMs: 10 * MINUTE,
  /** Messages returned by one GET of /messages. */
  pageSize: 50,
} as const;

/** 16 random bytes in base64url: PC ids, phone ids, message ids. */
export const ID_RE = /^[A-Za-z0-9_-]{22}$/;
/** 32 bytes in base64url: the challenge nonce and the pairing code and its hash. */
export const ID32_RE = /^[A-Za-z0-9_-]{43}$/;
export const B64U_RE = /^[A-Za-z0-9_-]+$/;
export const KIND_RE = /^[a-z][a-z0-9-]{0,23}$/;
/** FCM registration tokens are printable ASCII. */
export const FCM_TOKEN_RE = /^[\x21-\x7e]{1,4096}$/;
export const TIME_RE = /^\d{1,15}$/;

export const HEADER_PHONE = "MC-Phone";
export const HEADER_TIME = "MC-Time";
export const HEADER_SIGNATURE = "MC-Signature";

/** What the PC signs to answer the challenge. */
export function pcHelloText(pcId: string, nonce: string): string {
  return `mc1/pc-hello\n${pcId}\n${nonce}`;
}

/**
 * What a phone signs for each request. target is the path and query exactly as sent; bodyHash is the base64url
 * SHA-256 of the request body bytes (of no bytes for a request without a body).
 */
export function phoneRequestText(method: string, target: string, time: string, bodyHash: string): string {
  return `mc1/phone\n${method}\n${target}\n${time}\n${bodyHash}`;
}
