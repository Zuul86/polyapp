import assert from "node:assert/strict";
import { describe, it } from "node:test";
import {
  createJwksCache,
  handleEdgeRequest,
  parseAllowedEmails,
  sanitizeReturnTo,
  signCookieValue,
  verifyCookieValue,
  type EdgeEnv,
  type EdgeSessionPayload,
} from "../../netlify/edge-functions/lib/auth-core.ts";

const encoder = new TextEncoder();
const decoder = new TextDecoder();

const BASE_URL = "https://miniapp.example.netlify.app";
const GOOGLE_CLIENT_ID = "1234567890-test.apps.googleusercontent.com";
const GOOGLE_CLIENT_SECRET = "google-client-secret-value";
const SESSION_SECRET = "session-secret-at-least-32-chars-long-abc123";
const PROXY_SECRET = "proxy-secret-at-least-32-characters-long-xyz";
const ALLOWED_EMAIL = "owner@example.com";

function toBase64Url(bytes: Uint8Array): string {
  let binary = "";
  for (let i = 0; i < bytes.length; i += 1) {
    binary += String.fromCharCode(bytes[i]);
  }
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

function fromBase64Url(input: string): Uint8Array {
  const paddedLength = input.length + ((4 - (input.length % 4)) % 4);
  const padded = input.replace(/-/g, "+").replace(/_/g, "/").padEnd(paddedLength, "=");
  const binary = atob(padded);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i += 1) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}

function encodeJson(value: unknown): string {
  return toBase64Url(encoder.encode(JSON.stringify(value)));
}

async function generateRsaKeyMaterial(kid: string) {
  const keyPair = await crypto.subtle.generateKey(
    {
      name: "RSASSA-PKCS1-v1_5",
      modulusLength: 2048,
      publicExponent: new Uint8Array([1, 0, 1]),
      hash: "SHA-256",
    },
    true,
    ["sign", "verify"],
  );
  const jwk = (await crypto.subtle.exportKey("jwk", keyPair.publicKey)) as JsonWebKey & {
    kid?: string;
    use?: string;
    alg?: string;
  };
  jwk.kid = kid;
  jwk.use = "sig";
  jwk.alg = "RS256";
  return { privateKey: keyPair.privateKey, jwk };
}

async function signRs256Jwt(
  privateKey: CryptoKey,
  header: Record<string, unknown>,
  payload: Record<string, unknown>,
): Promise<string> {
  const signingInput = `${encodeJson(header)}.${encodeJson(payload)}`;
  const sig = new Uint8Array(
    await crypto.subtle.sign("RSASSA-PKCS1-v1_5", privateKey, encoder.encode(signingInput)),
  );
  return `${signingInput}.${toBase64Url(sig)}`;
}

async function verifyHs256Jwt(token: string, secret: string): Promise<Record<string, unknown>> {
  const parts = token.split(".");
  assert.equal(parts.length, 3);
  const header = JSON.parse(decoder.decode(fromBase64Url(parts[0]))) as { alg: string; typ: string };
  assert.equal(header.alg, "HS256");
  const key = await crypto.subtle.importKey(
    "raw",
    encoder.encode(secret),
    { name: "HMAC", hash: "SHA-256" },
    false,
    ["verify"],
  );
  const valid = await crypto.subtle.verify(
    "HMAC",
    key,
    fromBase64Url(parts[2]),
    encoder.encode(`${parts[0]}.${parts[1]}`),
  );
  assert.equal(valid, true);
  return JSON.parse(decoder.decode(fromBase64Url(parts[1]))) as Record<string, unknown>;
}

function getSetCookies(response: Response): string[] {
  return typeof response.headers.getSetCookie === "function"
    ? response.headers.getSetCookie()
    : [response.headers.get("set-cookie")].filter((v): v is string => Boolean(v));
}

function extractCookiePair(setCookies: string[], name: string): string {
  const match = setCookies.find((c) => c.startsWith(`${name}=`));
  assert.ok(match, `Expected Set-Cookie header for ${name}, got: ${setCookies.join(" | ")}`);
  return match.split(";")[0];
}

function baseEnv(overrides: Partial<EdgeEnv> = {}): EdgeEnv {
  return {
    googleClientId: GOOGLE_CLIENT_ID,
    googleClientSecret: GOOGLE_CLIENT_SECRET,
    sessionSecret: SESSION_SECRET,
    allowedEmails: `${ALLOWED_EMAIL}, second@example.com`,
    ...overrides,
  };
}

async function beginLogin(
  env: EdgeEnv,
  url: string = `${BASE_URL}/auth/login?returnTo=%2Fprivate%3Ftab%3D1`,
  nowMs: number = 1_700_000_000_000,
) {
  const loginRes = await handleEdgeRequest(new Request(url), env, { nowMs: () => nowMs });
  assert.ok(loginRes);
  assert.equal(loginRes.status, 302);
  const location = new URL(loginRes.headers.get("location")!);
  const setCookies = getSetCookies(loginRes);
  return { loginRes, location, setCookies };
}

function createGoogleMockFetch(options: {
  idToken: string;
  jwksKeys: JsonWebKey[];
  onTokenRequest?: (body: URLSearchParams) => void;
  onJwksFetch?: () => void;
  onUpstream?: (req: Request) => Response | Promise<Response>;
}): typeof fetch {
  return async (input, init) => {
    const url = typeof input === "string" ? input : input instanceof URL ? input.toString() : input.url;
    if (url === "https://oauth2.googleapis.com/token") {
      if (options.onTokenRequest) {
        options.onTokenRequest(new URLSearchParams(String(init?.body ?? "")));
      }
      return new Response(JSON.stringify({ id_token: options.idToken, access_token: "unused" }), {
        status: 200,
        headers: { "Content-Type": "application/json" },
      });
    }
    if (url === "https://www.googleapis.com/oauth2/v3/certs") {
      options.onJwksFetch?.();
      return new Response(JSON.stringify({ keys: options.jwksKeys }), {
        status: 200,
        headers: { "Content-Type": "application/json" },
      });
    }
    if (options.onUpstream) {
      return options.onUpstream(new Request(url, init));
    }
    throw new Error(`Unexpected fetch URL in test: ${url}`);
  };
}

describe("auth-core helpers", () => {
  it("sanitizes returnTo against open redirects and auth loops", () => {
    assert.equal(sanitizeReturnTo(null), "/");
    assert.equal(sanitizeReturnTo("/private?tab=1"), "/private?tab=1");
    assert.equal(sanitizeReturnTo("/tools/token-generator"), "/tools/token-generator");
    assert.equal(sanitizeReturnTo("//evil.example/path"), "/");
    assert.equal(sanitizeReturnTo("https://evil.example/path"), "/");
    assert.equal(sanitizeReturnTo("/auth/logout"), "/");
    assert.equal(sanitizeReturnTo("/auth/login"), "/");
    assert.equal(sanitizeReturnTo("/auth"), "/");
    assert.equal(sanitizeReturnTo("/foo\\bar"), "/");
    assert.equal(sanitizeReturnTo("/foo\r\nbar"), "/");
  });

  it("parses allowed emails case-insensitively and trims whitespace", () => {
    const parsed = parseAllowedEmails(" Owner@Example.com , ,user@test.org ");
    assert.deepEqual([...parsed], ["owner@example.com", "user@test.org"]);
  });

  it("round-trips Unicode payloads in HMAC cookies and rejects tampering", async () => {
    const payload: EdgeSessionPayload = {
      sub: "sub-1",
      email: "owner@example.com",
      name: "José Münch 🚀",
      iat: 100,
      exp: 500,
    };
    const signed = await signCookieValue(payload, SESSION_SECRET);
    const decoded = await verifyCookieValue<EdgeSessionPayload>(signed, SESSION_SECRET);
    assert.deepEqual(decoded, payload);
    assert.equal(await verifyCookieValue(signed, "different-secret-that-is-32-chars-long!"), null);
    assert.equal(await verifyCookieValue(`${signed}x`, SESSION_SECRET), null);
  });
});

describe("handleEdgeRequest", () => {
  it("keeps GET /api/health open with synthetic JSON in Static Mode even when auth vars are missing", async () => {
    const res = await handleEdgeRequest(new Request(`${BASE_URL}/api/health`), {}, { nowMs: () => 1_700_000_000_000 });
    assert.ok(res);
    assert.equal(res.status, 200);
    assert.equal(res.headers.get("cache-control"), "no-store");
    const json = (await res.json()) as Record<string, unknown>;
    assert.equal(json.status, "Healthy");
    assert.equal(json.storageMode, "Browser localStorage");
  });

  it("proxies GET /api/health to dashboardApiOrigin without requiring a session cookie", async () => {
    let seenUrl = "";
    const res = await handleEdgeRequest(
      new Request(`${BASE_URL}/api/health`),
      { dashboardApiOrigin: "https://func.example.com/" },
      {
        fetchFn: async (input) => {
          seenUrl = String(input);
          return new Response(JSON.stringify({ status: "Healthy", service: "Dashboard.Api" }), {
            status: 200,
            headers: { "Content-Type": "application/json" },
          });
        },
      },
    );
    assert.ok(res);
    assert.equal(seenUrl, "https://func.example.com/api/health");
    assert.equal(res.status, 200);
    assert.equal(res.headers.get("cache-control"), "no-store");
    assert.equal(((await res.json()) as { service: string }).service, "Dashboard.Api");
  });

  it("fails closed with 503 when required auth env vars are missing", async () => {
    const htmlRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/`, { headers: { Accept: "text/html" } }),
      {},
    );
    assert.ok(htmlRes);
    assert.equal(htmlRes.status, 503);
    assert.match(htmlRes.headers.get("content-type") ?? "", /text\/html/);

    const jsonRes = await handleEdgeRequest(new Request(`${BASE_URL}/auth/me`), {});
    assert.ok(jsonRes);
    assert.equal(jsonRes.status, 503);
    assert.match(jsonRes.headers.get("content-type") ?? "", /application\/json/);
  });

  it("allows loopback dev bypass only on loopback hosts", async () => {
    const localRes = await handleEdgeRequest(
      new Request("http://localhost:8888/"),
      { googleAuthDevBypass: "true" },
    );
    assert.equal(localRes, undefined);

    const prodRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/`, { headers: { Accept: "text/html" } }),
      { googleAuthDevBypass: "true" },
    );
    assert.ok(prodRes);
    assert.equal(prodRes.status, 503);
  });

  it("redirects unauthenticated HTML navigations to /auth/login and returns 401 for non-HTML assets", async () => {
    const htmlRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/tools/token-generator?preset=1`, { headers: { Accept: "text/html" } }),
      baseEnv(),
    );
    assert.ok(htmlRes);
    assert.equal(htmlRes.status, 302);
    assert.equal(
      htmlRes.headers.get("location"),
      "/auth/login?returnTo=%2Ftools%2Ftoken-generator%3Fpreset%3D1",
    );

    const wasmRes = await handleEdgeRequest(new Request(`${BASE_URL}/_framework/app.wasm`), baseEnv());
    assert.ok(wasmRes);
    assert.equal(wasmRes.status, 401);

    const settingsRes = await handleEdgeRequest(new Request(`${BASE_URL}/appsettings.json`), baseEnv());
    assert.ok(settingsRes);
    assert.equal(settingsRes.status, 401);
  });

  it("uses __Host- Secure cookies on HTTPS and plain cookies on loopback HTTP with PKCE S256", async () => {
    const httpsLogin = await beginLogin(baseEnv(), `${BASE_URL}/auth/login?returnTo=//evil.example`);
    assert.equal(httpsLogin.location.origin, "https://accounts.google.com");
    assert.equal(httpsLogin.location.searchParams.get("code_challenge_method"), "S256");
    assert.ok(httpsLogin.location.searchParams.get("code_challenge"));
    const httpsCookie = httpsLogin.setCookies[0];
    assert.match(httpsCookie, /^__Host-miniapp_oauth=/);
    assert.match(httpsCookie, /HttpOnly/);
    assert.match(httpsCookie, /Secure/);
    assert.match(httpsCookie, /SameSite=Lax/);
    assert.doesNotMatch(httpsCookie, /Domain=/i);

    const httpLogin = await beginLogin(baseEnv(), "http://localhost:8888/auth/login");
    const httpCookie = httpLogin.setCookies[0];
    assert.match(httpCookie, /^miniapp_oauth=/);
    assert.doesNotMatch(httpCookie, /; Secure/i);
  });

  it("completes OAuth callback with real RS256 ID token, sets session cookie, serves /auth/me, and passes static requests through", async () => {
    const nowMs = 1_700_000_000_000;
    const nowSec = Math.floor(nowMs / 1000);
    const { privateKey, jwk } = await generateRsaKeyMaterial("kid-1");
    const env = baseEnv({
      dashboardApiOrigin: "https://func.example.com",
      dashboardApiProxySecret: PROXY_SECRET,
    });

    const { location, setCookies } = await beginLogin(env, `${BASE_URL}/auth/login?returnTo=%2Fprivate`, nowMs);
    const state = location.searchParams.get("state")!;
    const nonce = location.searchParams.get("nonce")!;
    const oauthCookie = extractCookiePair(setCookies, "__Host-miniapp_oauth");

    const idToken = await signRs256Jwt(
      privateKey,
      { alg: "RS256", kid: "kid-1", typ: "JWT" },
      {
        iss: "https://accounts.google.com",
        aud: GOOGLE_CLIENT_ID,
        sub: "google-sub-42",
        email: "Owner@Example.com",
        email_verified: true,
        name: "Site Owner",
        picture: "https://lh3.googleusercontent.com/avatar.png",
        nonce,
        iat: nowSec,
        exp: nowSec + 3600,
      },
    );

    let capturedCodeVerifier = "";
    const fetchFn = createGoogleMockFetch({
      idToken,
      jwksKeys: [jwk],
      onTokenRequest: (params) => {
        capturedCodeVerifier = params.get("code_verifier") ?? "";
      },
    });

    const callbackRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/auth/callback?code=auth-code-123&state=${encodeURIComponent(state)}`, {
        headers: { Cookie: oauthCookie },
      }),
      env,
      { fetchFn, nowMs: () => nowMs, jwksCache: createJwksCache() },
    );

    assert.ok(callbackRes);
    assert.equal(callbackRes.status, 302);
    assert.equal(callbackRes.headers.get("location"), "/private");
    assert.ok(capturedCodeVerifier.length > 20);

    const callbackCookies = getSetCookies(callbackRes);
    const clearedOauth = callbackCookies.find((c) => c.startsWith("__Host-miniapp_oauth="));
    assert.ok(clearedOauth && /Max-Age=0/.test(clearedOauth));
    const sessionCookie = extractCookiePair(callbackCookies, "__Host-miniapp_session");

    // Authenticated static route returns undefined (pass-through to CDN)
    const staticPass = await handleEdgeRequest(
      new Request(`${BASE_URL}/private`, { headers: { Cookie: sessionCookie, Accept: "text/html" } }),
      env,
      { nowMs: () => nowMs },
    );
    assert.equal(staticPass, undefined);

    // /auth/me returns user metadata and apiProxyEnabled
    const meRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/auth/me`, { headers: { Cookie: sessionCookie } }),
      env,
      { nowMs: () => nowMs },
    );
    assert.ok(meRes);
    assert.equal(meRes.status, 200);
    assert.equal(meRes.headers.get("cross-origin-resource-policy"), "same-origin");
    assert.equal(meRes.headers.get("cache-control"), "no-store");
    const meJson = (await meRes.json()) as Record<string, unknown>;
    assert.equal(meJson.authenticated, true);
    assert.equal(meJson.authorized, true);
    assert.equal(meJson.email, ALLOWED_EMAIL);
    assert.equal(meJson.name, "Site Owner");
    assert.equal(meJson.provider, "Google");
    assert.equal(meJson.apiProxyEnabled, true);
  });

  it("rejects bad state, bad nonce, wrong aud/iss, expired token, alg none, unverified email, and non-allowlisted email", async () => {
    const nowMs = 1_700_000_000_000;
    const nowSec = Math.floor(nowMs / 1000);
    const { privateKey, jwk } = await generateRsaKeyMaterial("kid-check");
    const env = baseEnv();

    const runCallback = async (
      buildToken: (nonce: string) => Promise<string>,
      overrideState?: string,
      includeCookie: boolean = true,
    ) => {
      const { location, setCookies } = await beginLogin(env, `${BASE_URL}/auth/login`, nowMs);
      const state = overrideState ?? location.searchParams.get("state")!;
      const nonce = location.searchParams.get("nonce")!;
      const oauthCookie = extractCookiePair(setCookies, "__Host-miniapp_oauth");
      const idToken = await buildToken(nonce);
      const headers = new Headers();
      if (includeCookie) {
        headers.set("Cookie", oauthCookie);
      }
      return handleEdgeRequest(
        new Request(`${BASE_URL}/auth/callback?code=c&state=${encodeURIComponent(state)}`, { headers }),
        env,
        {
          fetchFn: createGoogleMockFetch({ idToken, jwksKeys: [jwk] }),
          nowMs: () => nowMs,
          jwksCache: createJwksCache(),
        },
      );
    };

    const validPayload = (nonce: string, overrides: Record<string, unknown> = {}) => ({
      iss: "https://accounts.google.com",
      aud: GOOGLE_CLIENT_ID,
      sub: "sub-x",
      email: ALLOWED_EMAIL,
      email_verified: true,
      nonce,
      iat: nowSec,
      exp: nowSec + 3600,
      ...overrides,
    });

    const badState = await runCallback(
      (nonce) => signRs256Jwt(privateKey, { alg: "RS256", kid: "kid-check" }, validPayload(nonce)),
      "wrong-state",
    );
    assert.equal(badState?.status, 400);

    const missingCookie = await runCallback(
      (nonce) => signRs256Jwt(privateKey, { alg: "RS256", kid: "kid-check" }, validPayload(nonce)),
      undefined,
      false,
    );
    assert.equal(missingCookie?.status, 400);

    const badNonce = await runCallback((_) =>
      signRs256Jwt(privateKey, { alg: "RS256", kid: "kid-check" }, validPayload("wrong-nonce")),
    );
    assert.equal(badNonce?.status, 401);

    const badAud = await runCallback((nonce) =>
      signRs256Jwt(privateKey, { alg: "RS256", kid: "kid-check" }, validPayload(nonce, { aud: "other-client" })),
    );
    assert.equal(badAud?.status, 401);

    const badIss = await runCallback((nonce) =>
      signRs256Jwt(privateKey, { alg: "RS256", kid: "kid-check" }, validPayload(nonce, { iss: "https://evil.example" })),
    );
    assert.equal(badIss?.status, 401);

    const expired = await runCallback((nonce) =>
      signRs256Jwt(privateKey, { alg: "RS256", kid: "kid-check" }, validPayload(nonce, { exp: nowSec - 120 })),
    );
    assert.equal(expired?.status, 401);

    const algNone = await runCallback(async (nonce) => `${encodeJson({ alg: "none" })}.${encodeJson(validPayload(nonce))}.`);
    assert.equal(algNone?.status, 401);

    const unverifiedEmail = await runCallback((nonce) =>
      signRs256Jwt(privateKey, { alg: "RS256", kid: "kid-check" }, validPayload(nonce, { email_verified: false })),
    );
    assert.equal(unverifiedEmail?.status, 401);

    const disallowed = await runCallback((nonce) =>
      signRs256Jwt(
        privateKey,
        { alg: "RS256", kid: "kid-check" },
        validPayload(nonce, { email: "<script>evil</script>@example.com" }),
      ),
    );
    assert.ok(disallowed);
    assert.equal(disallowed.status, 403);
    const body = await disallowed.text();
    assert.doesNotMatch(body, /<script>evil<\/script>/);
    assert.match(body, /&lt;script&gt;evil&lt;\/script&gt;@example\.com/);
    assert.equal(
      getSetCookies(disallowed).some((c) => c.startsWith("__Host-miniapp_session=") && !c.includes("Max-Age=0")),
      false,
    );
  });

  it("refreshes Google JWKS once when encountering a rotated unknown kid", async () => {
    const nowMs = 1_700_000_000_000;
    const nowSec = Math.floor(nowMs / 1000);
    const oldKey = await generateRsaKeyMaterial("old-kid");
    const newKey = await generateRsaKeyMaterial("new-kid");
    const cache = createJwksCache();
    cache.keys = [oldKey.jwk];
    cache.fetchedAtMs = nowMs;

    const env = baseEnv();
    const { location, setCookies } = await beginLogin(env, `${BASE_URL}/auth/login`, nowMs);
    const idToken = await signRs256Jwt(
      newKey.privateKey,
      { alg: "RS256", kid: "new-kid" },
      {
        iss: "https://accounts.google.com",
        aud: GOOGLE_CLIENT_ID,
        sub: "sub-rotated",
        email: ALLOWED_EMAIL,
        email_verified: true,
        nonce: location.searchParams.get("nonce")!,
        iat: nowSec,
        exp: nowSec + 3600,
      },
    );

    let jwksFetches = 0;
    const res = await handleEdgeRequest(
      new Request(
        `${BASE_URL}/auth/callback?code=c&state=${encodeURIComponent(location.searchParams.get("state")!)}`,
        { headers: { Cookie: extractCookiePair(setCookies, "__Host-miniapp_oauth") } },
      ),
      env,
      {
        fetchFn: createGoogleMockFetch({
          idToken,
          jwksKeys: [newKey.jwk],
          onJwksFetch: () => {
            jwksFetches += 1;
          },
        }),
        nowMs: () => nowMs,
        jwksCache: cache,
      },
    );

    assert.equal(jwksFetches, 1);
    assert.equal(res?.status, 302);
  });

  it("revokes active signed session immediately when email is removed from ALLOWED_EMAILS or cookie expires/tampers", async () => {
    const nowMs = 1_700_000_000_000;
    const nowSec = Math.floor(nowMs / 1000);
    const validSession: EdgeSessionPayload = {
      sub: "sub-1",
      email: ALLOWED_EMAIL,
      name: "Owner",
      iat: nowSec - 60,
      exp: nowSec + 3600,
    };
    const signed = await signCookieValue(validSession, SESSION_SECRET);
    const cookieHeader = `__Host-miniapp_session=${signed}`;

    const revokedEnv = baseEnv({
      allowedEmails: "someone-else@example.com",
      dashboardApiOrigin: "https://func.example.com",
      dashboardApiProxySecret: PROXY_SECRET,
    });

    const pageRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/`, { headers: { Cookie: cookieHeader, Accept: "text/html" } }),
      revokedEnv,
      { nowMs: () => nowMs },
    );
    assert.equal(pageRes?.status, 302);

    const meRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/auth/me`, { headers: { Cookie: cookieHeader } }),
      revokedEnv,
      { nowMs: () => nowMs },
    );
    assert.equal(meRes?.status, 401);

    const apiRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/api/items/widgets`, { headers: { Cookie: cookieHeader } }),
      revokedEnv,
      { nowMs: () => nowMs },
    );
    assert.equal(apiRes?.status, 401);

    const expiredRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/auth/me`, { headers: { Cookie: cookieHeader } }),
      baseEnv(),
      { nowMs: () => (nowSec + 4000) * 1000 },
    );
    assert.equal(expiredRes?.status, 401);

    const tamperedRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/auth/me`, { headers: { Cookie: `${cookieHeader}tamper` } }),
      baseEnv(),
      { nowMs: () => nowMs },
    );
    assert.equal(tamperedRes?.status, 401);
  });

  it("enforces CSRF-safe logout: GET renders form without clearing, cross-site POST returns 403, same-origin POST clears cookies and preserves localStorage", async () => {
    const getRes = await handleEdgeRequest(new Request(`${BASE_URL}/auth/logout`), baseEnv());
    assert.ok(getRes);
    assert.equal(getRes.status, 200);
    assert.equal(getRes.headers.get("clear-site-data"), null);
    assert.equal(getSetCookies(getRes).length, 0);
    const getBody = await getRes.text();
    assert.match(getBody, /<form method="post" action="\/auth\/logout">/i);

    const crossSiteRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/auth/logout`, {
        method: "POST",
        headers: { "Sec-Fetch-Site": "cross-site" },
      }),
      baseEnv(),
    );
    assert.equal(crossSiteRes?.status, 403);

    const postRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/auth/logout`, {
        method: "POST",
        headers: { "Sec-Fetch-Site": "same-origin" },
      }),
      baseEnv(),
    );
    assert.ok(postRes);
    assert.equal(postRes.status, 200);
    assert.equal(postRes.headers.get("clear-site-data"), '"cookies", "cache"');
    const cleared = getSetCookies(postRes);
    assert.ok(cleared.some((c) => c.startsWith("__Host-miniapp_session=") && /Max-Age=0/.test(c)));
    assert.ok(cleared.some((c) => c.startsWith("__Host-miniapp_oauth=") && /Max-Age=0/.test(c)));
  });

  it("proxies /api/* with fresh HS256 X-Edge-Auth, strips spoofed auth headers, and passes X-Webhook-Secret on POST /api/print-status", async () => {
    const nowMs = 1_700_000_000_000;
    const nowSec = Math.floor(nowMs / 1000);
    const env = baseEnv({
      dashboardApiOrigin: "https://func.example.com",
      dashboardApiProxySecret: PROXY_SECRET,
    });

    const unauthApi = await handleEdgeRequest(
      new Request(`${BASE_URL}/api/items/widgets`),
      env,
      { nowMs: () => nowMs },
    );
    assert.equal(unauthApi?.status, 401);

    const sessionToken = await signCookieValue(
      { sub: "sub-9", email: ALLOWED_EMAIL, name: "Owner", iat: nowSec, exp: nowSec + 3600 },
      SESSION_SECRET,
    );

    let capturedHeaders: Headers | null = null;
    const authApi = await handleEdgeRequest(
      new Request(`${BASE_URL}/api/items/widgets`, {
        method: "POST",
        headers: {
          Cookie: `__Host-miniapp_session=${sessionToken}`,
          Authorization: "Bearer spoofed",
          "X-Edge-Auth": "forged-jwt",
          "Content-Type": "application/json",
        },
        body: JSON.stringify({ title: "Test" }),
      }),
      env,
      {
        nowMs: () => nowMs,
        fetchFn: createGoogleMockFetch({
          idToken: "",
          jwksKeys: [],
          onUpstream: (req) => {
            capturedHeaders = new Headers(req.headers);
            return new Response(JSON.stringify({ ok: true }), {
              status: 200,
              headers: { "Content-Type": "application/json" },
            });
          },
        }),
      },
    );

    assert.equal(authApi?.status, 200);
    assert.ok(capturedHeaders);
    const headers = capturedHeaders as Headers;
    assert.equal(headers.get("authorization"), null);
    assert.equal(headers.get("cookie"), null);
    const edgeJwt = headers.get("x-edge-auth")!;
    assert.notEqual(edgeJwt, "forged-jwt");
    const claims = await verifyHs256Jwt(edgeJwt, PROXY_SECRET);
    assert.equal(claims.iss, "miniapp-netlify-edge");
    assert.equal(claims.aud, "dashboard-api");
    assert.equal(claims.email, ALLOWED_EMAIL);
    assert.equal(claims.email_verified, true);
    assert.equal(Number(claims.exp) - Number(claims.iat), 60);

    // Headless MQTT webhook without session cookie passes through with X-Edge-Auth stripped
    let webhookHeaders: Headers | null = null;
    const webhookRes = await handleEdgeRequest(
      new Request(`${BASE_URL}/api/print-status`, {
        method: "POST",
        headers: {
          "X-Webhook-Secret": "mqtt-secret",
          "X-Edge-Auth": "forged-on-webhook",
          "Content-Type": "application/json",
        },
        body: JSON.stringify({ state: "Printing" }),
      }),
      env,
      {
        nowMs: () => nowMs,
        fetchFn: createGoogleMockFetch({
          idToken: "",
          jwksKeys: [],
          onUpstream: (req) => {
            webhookHeaders = new Headers(req.headers);
            return new Response(JSON.stringify({ ok: true }), { status: 200 });
          },
        }),
      },
    );

    assert.equal(webhookRes?.status, 200);
    assert.equal((webhookHeaders as Headers | null)?.get("x-webhook-secret"), "mqtt-secret");
    assert.equal((webhookHeaders as Headers | null)?.get("x-edge-auth"), null);
  });
});
