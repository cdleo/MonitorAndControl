// Secrets, which `wrangler types` does not list.
interface Env {
  /** The Firebase service account key (JSON). Without it no pushes are sent. */
  FCM_SERVICE_ACCOUNT?: string;
}
declare namespace Cloudflare {
  interface Env {
    FCM_SERVICE_ACCOUNT?: string;
  }
}
