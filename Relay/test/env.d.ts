declare namespace Cloudflare {
  interface Env {
    /** Public half of the test service account, to check the token the relay signs. */
    TEST_FCM_PUBLIC_KEY: string;
  }
}
