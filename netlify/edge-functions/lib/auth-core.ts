export interface EdgeEnv {
  googleClientId?: string;
  googleClientSecret?: string;
  sessionSecret?: string;
  allowedEmails?: string;
  sessionTtlSeconds?: string;
  dashboardApiOrigin?: string;
  dashboardApiProxySecret?: string;
  googleAuthDevBypass?: string;
}

export interface EdgeSessionPayload {
  sub: string;
  email: string;
  name: string;
  picture?: string;
  iat: number;
  exp: number;
}

interface OAuthStatePayload {
  state: string;
  nonce: string;
  codeVerifier: string;
  returnTo: string;
  exp: number;
}

interface JwkKey {
  kty?: string;
  kid?: string;
  use?: string;
  alg?: string;
  n?: string;
  e?: string;
  [key: string]: unknown;
}

export interface JwksCache {
  keys: JwkKey[] | null;
  fetchedAtMs: number;
  ttlMs: number;
}

export interface EdgeRuntimeDeps {
  fetchFn?: typeof fetch;
  nowMs?: () => number;
  randomBytes?: (length: number) => Uint8Array;
  jwksCache?: JwksCache;
}

export type EdgeHandlerResult = Response | undefined;

const GOOGLE_AUTH_URL = "https://accounts.google.com/o/oauth2/v2/auth";
const GOOGLE_TOKEN_URL = "https://oauth2.googleapis.com/token";
const GOOGLE_JWKS_URL = "https://www.googleapis.com/oauth2/v3/certs";
const GOOGLE_ISSUERS = new Set(["https://accounts.google.com", "accounts.google.com"]);

const EDGE_PROXY_ISSUER = "miniapp-netlify-edge";
const EDGE_PROXY_AUDIENCE = "dashboard-api";
const EDGE_PROXY_TTL_SECONDS = 60;
const OAUTH_COOKIE_TTL_SECONDS = 600;
const DEFAULT_SESSION_TTL_SECONDS = 43200;
const MIN_SESSION_TTL_SECONDS = 300;
const MAX_SESSION_TTL_SECONDS = 604800;
const MIN_SECRET_LENGTH = 32;
const JWKS_DEFAULT_TTL_MS = 60 * 60 * 1000;
const MAX_RETURN_TO_LENGTH = 2048;
const CLOCK_SKEW_SECONDS = 60;

const STRIPPED_PROXY_HEADERS = new Set([
  "host",
  "cookie",
  "authorization",
  "x-edge-auth",
  "connection",
  "content-length",
]);

const STRIPPED_WEBHOOK_HEADERS = new Set([
  "host",
  "cookie",
  "x-edge-auth",
  "connection",
  "content-length",
]);

const encoder = new TextEncoder();
const decoder = new TextDecoder();

export function createJwksCache(ttlMs: number = JWKS_DEFAULT_TTL_MS): JwksCache {
  return {
    keys: null,
    fetchedAtMs: 0,
    ttlMs,
  };
}

function bytesToBase64Url(bytes: Uint8Array): string {
  let binary = "";
  for (let i = 0; i < bytes.length; i += 1) {
    binary += String.fromCharCode(bytes[i]);
  }
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

function base64UrlToBytes(input: string): Uint8Array | null {
  if (!/^[A-Za-z0-9\-_]*$/.test(input)) {
    return null;
  }
  const paddedLength = input.length + ((4 - (input.length % 4)) % 4);
  const padded = input.replace(/-/g, "+").replace(/_/g, "/").padEnd(paddedLength, "=");
  try {
    const binary = atob(padded);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i += 1) {
      bytes[i] = binary.charCodeAt(i);
    }
    return bytes;
  } catch {
    return null;
  }
}

function encodeJsonBase64Url(value: unknown): string {
  return bytesToBase64Url(encoder.encode(JSON.stringify(value)));
}

function decodeJsonBase64Url<T>(input: string): T | null {
  const bytes = base64UrlToBytes(input);
  if (!bytes) {
    return null;
  }
  try {
    return JSON.parse(decoder.decode(bytes)) as T;
  } catch {
    return null;
  }
}

function toArrayBuffer(bytes: Uint8Array): ArrayBuffer {
  return bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength) as ArrayBuffer;
}

async function importHmacKey(secret: string, usages: KeyUsage[]): Promise<CryptoKey> {
  return crypto.subtle.importKey(
    "raw",
    toArrayBuffer(encoder.encode(secret)),
    { name: "HMAC", hash: "SHA-256" },
    false,
    usages,
  );
}

async function fixedTimeEqualStrings(a: string, b: string): Promise<boolean> {
  const digestA = new Uint8Array(await crypto.subtle.digest("SHA-256", toArrayBuffer(encoder.encode(a))));
  const digestB = new Uint8Array(await crypto.subtle.digest("SHA-256", toArrayBuffer(encoder.encode(b))));
  let diff = 0;
  for (let i = 0; i < digestA.length; i += 1) {
    diff |= digestA[i] ^ digestB[i];
  }
  return diff === 0;
}

export async function signCookieValue(payload: unknown, secret: string): Promise<string> {
  const encodedPayload = encodeJsonBase64Url(payload);
  const key = await importHmacKey(secret, ["sign"]);
  const signature = new Uint8Array(
    await crypto.subtle.sign("HMAC", key, toArrayBuffer(encoder.encode(encodedPayload))),
  );
  return `${encodedPayload}.${bytesToBase64Url(signature)}`;
}

export async function verifyCookieValue<T>(value: string, secret: string): Promise<T | null> {
  const parts = value.split(".");
  if (parts.length !== 2 || !parts[0] || !parts[1]) {
    return null;
  }
  const sigBytes = base64UrlToBytes(parts[1]);
  if (!sigBytes) {
    return null;
  }
  const key = await importHmacKey(secret, ["verify"]);
  const valid = await crypto.subtle.verify(
    "HMAC",
    key,
    toArrayBuffer(sigBytes),
    toArrayBuffer(encoder.encode(parts[0])),
  );
  if (!valid) {
    return null;
  }
  return decodeJsonBase64Url<T>(parts[0]);
}

export async function mintEdgeProxyJwt(
  session: EdgeSessionPayload,
  proxySecret: string,
  nowSec: number,
): Promise<string> {
  const headerB64 = encodeJsonBase64Url({ alg: "HS256", typ: "JWT" });
  const payloadB64 = encodeJsonBase64Url({
    iss: EDGE_PROXY_ISSUER,
    aud: EDGE_PROXY_AUDIENCE,
    sub: session.sub,
    email: session.email,
    email_verified: true,
    name: session.name,
    iat: nowSec,
    nbf: nowSec,
    exp: nowSec + EDGE_PROXY_TTL_SECONDS,
  });
  const signingInput = `${headerB64}.${payloadB64}`;
  const key = await importHmacKey(proxySecret, ["sign"]);
  const sig = new Uint8Array(
    await crypto.subtle.sign("HMAC", key, toArrayBuffer(encoder.encode(signingInput))),
  );
  return `${signingInput}.${bytesToBase64Url(sig)}`;
}

export function parseAllowedEmails(raw?: string): Set<string> {
  const set = new Set<string>();
  if (!raw) {
    return set;
  }
  for (const entry of raw.split(",")) {
    const normalized = entry.trim().toLowerCase();
    if (normalized) {
      set.add(normalized);
    }
  }
  return set;
}

export function sanitizeReturnTo(raw: string | null): string {
  if (!raw) {
    return "/";
  }
  if (raw.length > MAX_RETURN_TO_LENGTH) {
    return "/";
  }
  if (!raw.startsWith("/") || raw.startsWith("//")) {
    return "/";
  }
  if (raw.includes("\\") || raw.includes("\r") || raw.includes("\n")) {
    return "/";
  }
  const pathOnly = raw.split("?")[0].split("#")[0];
  if (pathOnly === "/auth" || pathOnly.startsWith("/auth/")) {
    return "/";
  }
  return raw;
}

function isLoopbackHostname(hostname: string): boolean {
  const trimmed = hostname.trim().toLowerCase().replace(/^\[|\]$/g, "");
  return trimmed === "localhost" || trimmed === "127.0.0.1" || trimmed === "::1";
}

function getCookieNames(url: URL): { session: string; oauth: string; secure: boolean } {
  const isLoopbackHttp = url.protocol === "http:" && isLoopbackHostname(url.hostname);
  if (isLoopbackHttp) {
    return {
      session: "miniapp_session",
      oauth: "miniapp_oauth",
      secure: false,
    };
  }
  return {
    session: "__Host-miniapp_session",
    oauth: "__Host-miniapp_oauth",
    secure: true,
  };
}

function buildCookieHeader(name: string, value: string, maxAgeSeconds: number, secure: boolean): string {
  const parts = [
    `${name}=${value}`,
    "Path=/",
    `Max-Age=${Math.max(0, Math.floor(maxAgeSeconds))}`,
    "HttpOnly",
    "SameSite=Lax",
  ];
  if (secure) {
    parts.push("Secure");
  }
  return parts.join("; ");
}

function parseCookies(headerValue: string | null): Map<string, string> {
  const cookies = new Map<string, string>();
  if (!headerValue) {
    return cookies;
  }
  for (const pair of headerValue.split(";")) {
    const eqIndex = pair.indexOf("=");
    if (eqIndex <= 0) {
      continue;
    }
    const name = pair.slice(0, eqIndex).trim();
    const val = pair.slice(eqIndex + 1).trim();
    if (name) {
      cookies.set(name, val);
    }
  }
  return cookies;
}

function applySecurityHeaders(headers: Headers): Headers {
  headers.set("X-Content-Type-Options", "nosniff");
  headers.set("X-Frame-Options", "DENY");
  headers.set("Content-Security-Policy", "frame-ancestors 'none'");
  headers.set("Referrer-Policy", "strict-origin-when-cross-origin");
  headers.set("Cross-Origin-Opener-Policy", "same-origin-allow-popups");
  headers.set("Cache-Control", "no-store");
  return headers;
}

function htmlEscape(value: string): string {
  return value
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;")
    .replace(/'/g, "&#39;");
}

function htmlResponse(status: number, title: string, bodyHtml: string, extraHeaders?: Headers): Response {
  const headers = extraHeaders ? new Headers(extraHeaders) : new Headers();
  applySecurityHeaders(headers);
  headers.set("Content-Type", "text/html; charset=utf-8");

  const doc = `<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>${htmlEscape(title)} • MiniAppHub</title>
  <style>
    :root { color-scheme: dark; }
    body {
      margin: 0;
      min-height: 100vh;
      display: flex;
      align-items: center;
      justify-content: center;
      padding: 1.5rem;
      background: #0f172a;
      color: #e2e8f0;
      font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif;
    }
    .card {
      width: 100%;
      max-width: 460px;
      background: #1e293b;
      border: 1px solid #334155;
      border-radius: 12px;
      padding: 2rem;
      box-shadow: 0 20px 40px rgba(0, 0, 0, 0.35);
    }
    .badge {
      display: inline-block;
      font-size: 0.75rem;
      font-weight: 600;
      letter-spacing: 0.04em;
      text-transform: uppercase;
      color: #38bdf8;
      background: rgba(56, 189, 248, 0.14);
      padding: 0.25rem 0.6rem;
      border-radius: 999px;
      margin-bottom: 1rem;
    }
    h1 { margin: 0 0 0.75rem; font-size: 1.4rem; color: #f8fafc; }
    p { margin: 0 0 1.25rem; line-height: 1.55; color: #cbd5e1; }
    code { color: #7dd3fc; }
    .btn {
      display: inline-block;
      padding: 0.6rem 1.15rem;
      border-radius: 8px;
      border: 1px solid #38bdf8;
      background: #0284c7;
      color: #ffffff;
      font-weight: 600;
      font-size: 0.95rem;
      text-decoration: none;
      cursor: pointer;
    }
    .btn:hover { background: #0369a1; }
  </style>
</head>
<body>
  <main class="card">
    ${bodyHtml}
  </main>
</body>
</html>`;

  return new Response(doc, { status, headers });
}

function jsonResponse(status: number, body: unknown, extraHeaders?: Headers): Response {
  const headers = extraHeaders ? new Headers(extraHeaders) : new Headers();
  applySecurityHeaders(headers);
  headers.set("Content-Type", "application/json; charset=utf-8");
  return new Response(JSON.stringify(body), { status, headers });
}

function redirectResponse(location: string, extraHeaders?: Headers): Response {
  const headers = extraHeaders ? new Headers(extraHeaders) : new Headers();
  applySecurityHeaders(headers);
  headers.set("Location", location);
  return new Response(null, { status: 302, headers });
}

function isApiProxyEnabled(env: EdgeEnv): boolean {
  return Boolean(
    env.dashboardApiOrigin?.trim() &&
      env.dashboardApiProxySecret &&
      env.dashboardApiProxySecret.length >= MIN_SECRET_LENGTH,
  );
}

function trimOrigin(origin: string): string {
  return origin.trim().replace(/\/+$/g, "");
}

function parseSessionTtl(raw?: string): number {
  const parsed = Number.parseInt(raw ?? "", 10);
  if (!Number.isFinite(parsed)) {
    return DEFAULT_SESSION_TTL_SECONDS;
  }
  return Math.min(MAX_SESSION_TTL_SECONDS, Math.max(MIN_SESSION_TTL_SECONDS, parsed));
}

function isJsonPreferred(request: Request, pathname: string): boolean {
  if (pathname === "/auth/me" || pathname.startsWith("/api/")) {
    return true;
  }
  const accept = request.headers.get("accept") ?? "";
  return accept.includes("application/json");
}

function isHtmlNavigation(request: Request): boolean {
  if (request.method !== "GET" && request.method !== "HEAD") {
    return false;
  }
  const accept = request.headers.get("accept") ?? "";
  const fetchMode = request.headers.get("sec-fetch-mode") ?? "";
  return accept.includes("text/html") || fetchMode === "navigate";
}

function hasValidRequiredConfig(env: EdgeEnv, allowedEmails: Set<string>): boolean {
  return Boolean(
    env.googleClientId?.trim() &&
      env.googleClientSecret?.trim() &&
      env.sessionSecret &&
      env.sessionSecret.length >= MIN_SECRET_LENGTH &&
      allowedEmails.size > 0,
  );
}

async function readValidSession(
  request: Request,
  cookieName: string,
  sessionSecret: string,
  allowedEmails: Set<string>,
  nowSec: number,
): Promise<{ session: EdgeSessionPayload | null; hadCookie: boolean }> {
  const cookies = parseCookies(request.headers.get("cookie"));
  const rawCookie = cookies.get(cookieName);
  if (!rawCookie) {
    return { session: null, hadCookie: false };
  }
  const payload = await verifyCookieValue<EdgeSessionPayload>(rawCookie, sessionSecret);
  if (!payload) {
    return { session: null, hadCookie: true };
  }
  if (
    typeof payload.email !== "string" ||
    typeof payload.sub !== "string" ||
    typeof payload.exp !== "number" ||
    payload.exp <= nowSec
  ) {
    return { session: null, hadCookie: true };
  }
  const normalizedEmail = payload.email.trim().toLowerCase();
  if (!normalizedEmail || !allowedEmails.has(normalizedEmail)) {
    return { session: null, hadCookie: true };
  }
  return {
    session: {
      sub: payload.sub,
      email: normalizedEmail,
      name: typeof payload.name === "string" && payload.name.trim() ? payload.name.trim() : normalizedEmail,
      picture: typeof payload.picture === "string" ? payload.picture : undefined,
      iat: typeof payload.iat === "number" ? payload.iat : nowSec,
      exp: payload.exp,
    },
    hadCookie: true,
  };
}

async function fetchGoogleJwks(
  fetchFn: typeof fetch,
  cache: JwksCache,
  nowMs: number,
  forceRefresh: boolean,
): Promise<JwkKey[]> {
  if (!forceRefresh && cache.keys && nowMs - cache.fetchedAtMs < cache.ttlMs) {
    return cache.keys;
  }
  const res = await fetchFn(GOOGLE_JWKS_URL, {
    method: "GET",
    headers: { Accept: "application/json" },
  });
  if (!res.ok) {
    throw new Error(`Failed to fetch Google JWKS (HTTP ${res.status})`);
  }
  const body = (await res.json()) as { keys?: JwkKey[] };
  if (!Array.isArray(body.keys)) {
    throw new Error("Invalid Google JWKS payload");
  }
  cache.keys = body.keys;
  cache.fetchedAtMs = nowMs;
  return body.keys;
}

function findMatchingRsaJwk(keys: JwkKey[], kid: string): JwkKey | undefined {
  return keys.find(
    (k) =>
      k.kid === kid &&
      k.kty === "RSA" &&
      (!k.use || k.use === "sig") &&
      (!k.alg || k.alg === "RS256"),
  );
}

interface VerifiedGoogleClaims {
  sub: string;
  email: string;
  name: string;
  picture?: string;
}

async function verifyGoogleIdToken(
  idToken: string,
  expectedClientId: string,
  expectedNonce: string,
  nowMs: number,
  fetchFn: typeof fetch,
  cache: JwksCache,
): Promise<VerifiedGoogleClaims | null> {
  const parts = idToken.split(".");
  if (parts.length !== 3 || !parts[0] || !parts[1] || !parts[2]) {
    return null;
  }

  const header = decodeJsonBase64Url<{ alg?: unknown; kid?: unknown }>(parts[0]);
  if (!header || header.alg !== "RS256" || typeof header.kid !== "string" || !header.kid) {
    return null;
  }

  const sigBytes = base64UrlToBytes(parts[2]);
  if (!sigBytes) {
    return null;
  }

  let keys: JwkKey[];
  try {
    keys = await fetchGoogleJwks(fetchFn, cache, nowMs, false);
  } catch {
    return null;
  }

  let jwk = findMatchingRsaJwk(keys, header.kid);
  if (!jwk) {
    try {
      keys = await fetchGoogleJwks(fetchFn, cache, nowMs, true);
    } catch {
      return null;
    }
    jwk = findMatchingRsaJwk(keys, header.kid);
  }
  if (!jwk) {
    return null;
  }

  let cryptoKey: CryptoKey;
  try {
    cryptoKey = await crypto.subtle.importKey(
      "jwk",
      jwk as JsonWebKey,
      { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" },
      false,
      ["verify"],
    );
  } catch {
    return null;
  }

  const signingInput = encoder.encode(`${parts[0]}.${parts[1]}`);
  const signatureValid = await crypto.subtle.verify(
    "RSASSA-PKCS1-v1_5",
    cryptoKey,
    toArrayBuffer(sigBytes),
    toArrayBuffer(signingInput),
  );
  if (!signatureValid) {
    return null;
  }

  const payload = decodeJsonBase64Url<Record<string, unknown>>(parts[1]);
  if (!payload) {
    return null;
  }

  const nowSec = Math.floor(nowMs / 1000);
  if (typeof payload.iss !== "string" || !GOOGLE_ISSUERS.has(payload.iss)) {
    return null;
  }
  if (payload.aud !== expectedClientId) {
    return null;
  }
  if (typeof payload.exp !== "number" || payload.exp + CLOCK_SKEW_SECONDS <= nowSec) {
    return null;
  }
  if (typeof payload.nbf === "number" && payload.nbf - CLOCK_SKEW_SECONDS > nowSec) {
    return null;
  }
  if (typeof payload.nonce !== "string" || !(await fixedTimeEqualStrings(payload.nonce, expectedNonce))) {
    return null;
  }
  if (payload.email_verified !== true) {
    return null;
  }
  if (typeof payload.sub !== "string" || !payload.sub.trim()) {
    return null;
  }
  if (typeof payload.email !== "string" || !payload.email.trim()) {
    return null;
  }

  const normalizedEmail = payload.email.trim().toLowerCase();
  const displayName =
    typeof payload.name === "string" && payload.name.trim() ? payload.name.trim() : normalizedEmail;

  return {
    sub: payload.sub,
    email: normalizedEmail,
    name: displayName,
    picture: typeof payload.picture === "string" ? payload.picture : undefined,
  };
}

function buildProxiedResponse(upstream: Response, isHead: boolean): Response {
  const headers = new Headers(upstream.headers);
  headers.set("Cache-Control", "no-store");
  headers.set("X-Content-Type-Options", "nosniff");
  headers.delete("content-length");
  headers.delete("content-encoding");
  return new Response(isHead ? null : upstream.body, {
    status: upstream.status,
    statusText: upstream.statusText,
    headers,
  });
}

function isSameOriginLogoutPost(request: Request, url: URL): boolean {
  const fetchSite = request.headers.get("sec-fetch-site");
  if (fetchSite !== null) {
    const normalized = fetchSite.trim().toLowerCase();
    return normalized === "same-origin" || normalized === "none";
  }
  const origin = request.headers.get("origin");
  if (origin !== null) {
    return origin.trim() === url.origin;
  }
  return false;
}

export async function handleEdgeRequest(
  request: Request,
  env: EdgeEnv,
  deps: EdgeRuntimeDeps = {},
): Promise<EdgeHandlerResult> {
  const url = new URL(request.url);
  const fetchFn = deps.fetchFn ?? fetch;
  const nowMs = deps.nowMs ?? (() => Date.now());
  const randomBytes = deps.randomBytes ?? ((len: number) => crypto.getRandomValues(new Uint8Array(len)));
  const jwksCache = deps.jwksCache ?? createJwksCache();
  const currentNowMs = nowMs();
  const nowSec = Math.floor(currentNowMs / 1000);
  const cookieNames = getCookieNames(url);

  // Step A: GET /api/health is always open (even when auth env vars are missing).
  if (url.pathname === "/api/health" && (request.method === "GET" || request.method === "HEAD")) {
    const origin = env.dashboardApiOrigin?.trim();
    if (origin) {
      const upstream = await fetchFn(`${trimOrigin(origin)}/api/health`, {
        method: request.method,
        headers: { Accept: "application/json" },
      });
      return buildProxiedResponse(upstream, request.method === "HEAD");
    }

    const staticPayload = {
      status: "Healthy",
      service: "MiniAppHub Edge (Static Mode)",
      storageMode: "Browser localStorage",
      timestampUtc: new Date(currentNowMs).toISOString(),
    };
    const res = jsonResponse(200, staticPayload);
    if (request.method === "HEAD") {
      return new Response(null, { status: 200, headers: res.headers });
    }
    return res;
  }

  // Step B: Loopback-only development bypass.
  if (env.googleAuthDevBypass === "true" && isLoopbackHostname(url.hostname)) {
    return undefined;
  }

  // Step C: Fail closed when required authentication configuration is missing.
  const allowedEmails = parseAllowedEmails(env.allowedEmails);
  if (!hasValidRequiredConfig(env, allowedEmails)) {
    if (isJsonPreferred(request, url.pathname)) {
      return jsonResponse(503, { error: "Authentication service is not configured." });
    }
    return htmlResponse(
      503,
      "Auth Not Configured",
      `<div class="badge">Configuration Required</div>
       <h1>Authentication Not Configured</h1>
       <p>This site requires <code>GOOGLE_CLIENT_ID</code>, <code>GOOGLE_CLIENT_SECRET</code>, <code>SESSION_SECRET</code> (32+ characters), and <code>ALLOWED_EMAILS</code> to be configured in Netlify environment variables.</p>`,
    );
  }

  const googleClientId = env.googleClientId!.trim();
  const googleClientSecret = env.googleClientSecret!.trim();
  const sessionSecret = env.sessionSecret!;

  // Step D: GET /auth/login
  if (url.pathname === "/auth/login" && request.method === "GET") {
    const state = bytesToBase64Url(randomBytes(32));
    const nonce = bytesToBase64Url(randomBytes(32));
    const codeVerifier = bytesToBase64Url(randomBytes(32));
    const codeChallengeBytes = new Uint8Array(
      await crypto.subtle.digest("SHA-256", toArrayBuffer(encoder.encode(codeVerifier))),
    );
    const codeChallenge = bytesToBase64Url(codeChallengeBytes);
    const returnTo = sanitizeReturnTo(url.searchParams.get("returnTo"));

    const oauthPayload: OAuthStatePayload = {
      state,
      nonce,
      codeVerifier,
      returnTo,
      exp: nowSec + OAUTH_COOKIE_TTL_SECONDS,
    };
    const signedOauth = await signCookieValue(oauthPayload, sessionSecret);

    const authUrl = new URL(GOOGLE_AUTH_URL);
    authUrl.searchParams.set("client_id", googleClientId);
    authUrl.searchParams.set("redirect_uri", `${url.origin}/auth/callback`);
    authUrl.searchParams.set("response_type", "code");
    authUrl.searchParams.set("scope", "openid email profile");
    authUrl.searchParams.set("state", state);
    authUrl.searchParams.set("nonce", nonce);
    authUrl.searchParams.set("code_challenge", codeChallenge);
    authUrl.searchParams.set("code_challenge_method", "S256");
    authUrl.searchParams.set("prompt", "select_account");

    const headers = new Headers();
    headers.append(
      "Set-Cookie",
      buildCookieHeader(cookieNames.oauth, signedOauth, OAUTH_COOKIE_TTL_SECONDS, cookieNames.secure),
    );
    return redirectResponse(authUrl.toString(), headers);
  }

  // Step E: GET /auth/callback
  if (url.pathname === "/auth/callback" && request.method === "GET") {
    const clearOauthHeaders = new Headers();
    clearOauthHeaders.append(
      "Set-Cookie",
      buildCookieHeader(cookieNames.oauth, "", 0, cookieNames.secure),
    );

    const oauthError = url.searchParams.get("error");
    if (oauthError) {
      return htmlResponse(
        403,
        "Sign-In Cancelled",
        `<div class="badge">Sign-In Failed</div>
         <h1>Google Sign-In Was Cancelled</h1>
         <p>Google returned an error: <code>${htmlEscape(oauthError)}</code>.</p>
         <a class="btn" href="/auth/login">Try again</a>`,
        clearOauthHeaders,
      );
    }

    const code = url.searchParams.get("code");
    const state = url.searchParams.get("state");
    const cookies = parseCookies(request.headers.get("cookie"));
    const rawOauthCookie = cookies.get(cookieNames.oauth);

    if (!code || !state || !rawOauthCookie) {
      return htmlResponse(
        400,
        "Invalid Sign-In State",
        `<div class="badge">Invalid Request</div>
         <h1>Sign-In Session Expired</h1>
         <p>Missing OAuth callback parameters or session state. Please start sign-in again.</p>
         <a class="btn" href="/auth/login">Sign in with Google</a>`,
        clearOauthHeaders,
      );
    }

    const oauthData = await verifyCookieValue<OAuthStatePayload>(rawOauthCookie, sessionSecret);
    if (
      !oauthData ||
      typeof oauthData.state !== "string" ||
      typeof oauthData.nonce !== "string" ||
      typeof oauthData.codeVerifier !== "string" ||
      typeof oauthData.exp !== "number" ||
      oauthData.exp <= nowSec ||
      !(await fixedTimeEqualStrings(state, oauthData.state))
    ) {
      return htmlResponse(
        400,
        "Invalid Sign-In State",
        `<div class="badge">Invalid State</div>
         <h1>Sign-In Verification Failed</h1>
         <p>The sign-in state cookie is invalid or expired. Please try again.</p>
         <a class="btn" href="/auth/login">Sign in with Google</a>`,
        clearOauthHeaders,
      );
    }

    const tokenBody = new URLSearchParams({
      code,
      client_id: googleClientId,
      client_secret: googleClientSecret,
      redirect_uri: `${url.origin}/auth/callback`,
      grant_type: "authorization_code",
      code_verifier: oauthData.codeVerifier,
    });

    let tokenRes: Response;
    try {
      tokenRes = await fetchFn(GOOGLE_TOKEN_URL, {
        method: "POST",
        headers: { "Content-Type": "application/x-www-form-urlencoded", Accept: "application/json" },
        body: tokenBody.toString(),
      });
    } catch {
      return htmlResponse(
        502,
        "Token Exchange Failed",
        `<div class="badge">Provider Error</div>
         <h1>Unable to Contact Google</h1>
         <p>Could not complete the OAuth token exchange with Google. Please try again shortly.</p>
         <a class="btn" href="/auth/login">Try again</a>`,
        clearOauthHeaders,
      );
    }

    if (!tokenRes.ok) {
      return htmlResponse(
        502,
        "Token Exchange Failed",
        `<div class="badge">Provider Error</div>
         <h1>Google Token Exchange Rejected</h1>
         <p>Google returned HTTP ${tokenRes.status} while completing sign-in.</p>
         <a class="btn" href="/auth/login">Try again</a>`,
        clearOauthHeaders,
      );
    }

    const tokenJson = (await tokenRes.json().catch(() => null)) as { id_token?: unknown } | null;
    if (!tokenJson || typeof tokenJson.id_token !== "string" || !tokenJson.id_token) {
      return htmlResponse(
        502,
        "Missing ID Token",
        `<div class="badge">Provider Error</div>
         <h1>Missing Google ID Token</h1>
         <p>Google did not return an ID token for this sign-in attempt.</p>
         <a class="btn" href="/auth/login">Try again</a>`,
        clearOauthHeaders,
      );
    }

    const verified = await verifyGoogleIdToken(
      tokenJson.id_token,
      googleClientId,
      oauthData.nonce,
      currentNowMs,
      fetchFn,
      jwksCache,
    );
    if (!verified) {
      return htmlResponse(
        401,
        "Invalid Token",
        `<div class="badge">Verification Failed</div>
         <h1>Could Not Verify Google Account</h1>
         <p>The returned Google ID token failed cryptographic or claim verification (including verified email checks).</p>
         <a class="btn" href="/auth/login">Try again</a>`,
        clearOauthHeaders,
      );
    }

    if (!allowedEmails.has(verified.email)) {
      return htmlResponse(
        403,
        "Access Restricted",
        `<div class="badge">Access Restricted</div>
         <h1>Account Not Authorized</h1>
         <p>Signed in as <strong>${htmlEscape(verified.email)}</strong>, which is not on the allowed list for MiniAppHub.</p>
         <a class="btn" href="/auth/login">Try a different Google account</a>`,
        clearOauthHeaders,
      );
    }

    const ttlSeconds = parseSessionTtl(env.sessionTtlSeconds);
    const sessionPayload: EdgeSessionPayload = {
      sub: verified.sub,
      email: verified.email,
      name: verified.name,
      picture: verified.picture,
      iat: nowSec,
      exp: nowSec + ttlSeconds,
    };
    const signedSession = await signCookieValue(sessionPayload, sessionSecret);
    clearOauthHeaders.append(
      "Set-Cookie",
      buildCookieHeader(cookieNames.session, signedSession, ttlSeconds, cookieNames.secure),
    );
    return redirectResponse(sanitizeReturnTo(oauthData.returnTo), clearOauthHeaders);
  }

  // Step F: /auth/logout (GET confirmation page; POST CSRF-checked sign-out)
  if (url.pathname === "/auth/logout") {
    if (request.method === "GET") {
      return htmlResponse(
        200,
        "Sign Out",
        `<div class="badge">Confirm Sign Out</div>
         <h1>Sign Out of MiniAppHub?</h1>
         <p>Signing out clears your session cookie and cached views while preserving local browser data and theme preferences.</p>
         <form method="post" action="/auth/logout">
           <button type="submit" class="btn">Sign out</button>
         </form>`,
      );
    }

    if (request.method === "POST") {
      if (!isSameOriginLogoutPost(request, url)) {
        return jsonResponse(403, { error: "Cross-site logout request rejected." });
      }
      const headers = new Headers();
      headers.append(
        "Set-Cookie",
        buildCookieHeader(cookieNames.session, "", 0, cookieNames.secure),
      );
      headers.append(
        "Set-Cookie",
        buildCookieHeader(cookieNames.oauth, "", 0, cookieNames.secure),
      );
      headers.set("Clear-Site-Data", '"cookies", "cache"');
      return htmlResponse(
        200,
        "Signed Out",
        `<div class="badge">Signed Out</div>
         <h1>You Have Been Signed Out</h1>
         <p>Your MiniAppHub session has been ended.</p>
         <a class="btn" href="/auth/login">Sign in with Google</a>`,
        headers,
      );
    }

    return jsonResponse(405, { error: "Method not allowed." });
  }

  // Step G: GET /auth/me
  if (url.pathname === "/auth/me" && request.method === "GET") {
    const meHeaders = new Headers();
    meHeaders.set("Cross-Origin-Resource-Policy", "same-origin");
    const { session } = await readValidSession(request, cookieNames.session, sessionSecret, allowedEmails, nowSec);
    if (!session) {
      return jsonResponse(401, { authenticated: false, authorized: false }, meHeaders);
    }
    return jsonResponse(
      200,
      {
        authenticated: true,
        authorized: true,
        email: session.email,
        name: session.name,
        picture: session.picture ?? null,
        provider: "Google",
        expiresAtUtc: new Date(session.exp * 1000).toISOString(),
        apiProxyEnabled: isApiProxyEnabled(env),
      },
      meHeaders,
    );
  }

  // Step H: /api/* proxy when DASHBOARD_API_ORIGIN is configured
  const apiOrigin = env.dashboardApiOrigin?.trim();
  if (apiOrigin && (url.pathname.startsWith("/api/") || url.pathname === "/api")) {
    const { session } = await readValidSession(request, cookieNames.session, sessionSecret, allowedEmails, nowSec);

    if (
      !session &&
      request.method === "POST" &&
      url.pathname === "/api/print-status" &&
      request.headers.has("x-webhook-secret")
    ) {
      const forwardHeaders = new Headers();
      request.headers.forEach((value, key) => {
        if (!STRIPPED_WEBHOOK_HEADERS.has(key.toLowerCase())) {
          forwardHeaders.set(key, value);
        }
      });
      const body = await request.arrayBuffer();
      const upstream = await fetchFn(`${trimOrigin(apiOrigin)}${url.pathname}${url.search}`, {
        method: request.method,
        headers: forwardHeaders,
        body,
      });
      return buildProxiedResponse(upstream, false);
    }

    if (!session) {
      return jsonResponse(401, { error: "Authentication required." });
    }

    if (!env.dashboardApiProxySecret || env.dashboardApiProxySecret.length < MIN_SECRET_LENGTH) {
      return jsonResponse(503, { error: "API proxy secret not configured." });
    }

    const forwardHeaders = new Headers();
    request.headers.forEach((value, key) => {
      if (!STRIPPED_PROXY_HEADERS.has(key.toLowerCase())) {
        forwardHeaders.set(key, value);
      }
    });
    const edgeJwt = await mintEdgeProxyJwt(session, env.dashboardApiProxySecret, nowSec);
    forwardHeaders.set("X-Edge-Auth", edgeJwt);

    const hasBody = request.method !== "GET" && request.method !== "HEAD";
    const body = hasBody ? await request.arrayBuffer() : undefined;
    const upstream = await fetchFn(`${trimOrigin(apiOrigin)}${url.pathname}${url.search}`, {
      method: request.method,
      headers: forwardHeaders,
      body,
    });
    return buildProxiedResponse(upstream, request.method === "HEAD");
  }

  // Step I: All other routes/assets require an allowlisted session cookie.
  const { session, hadCookie } = await readValidSession(
    request,
    cookieNames.session,
    sessionSecret,
    allowedEmails,
    nowSec,
  );
  if (session) {
    return undefined;
  }

  if (isHtmlNavigation(request)) {
    const returnTo = sanitizeReturnTo(`${url.pathname}${url.search}`);
    const headers = new Headers();
    if (hadCookie) {
      headers.append(
        "Set-Cookie",
        buildCookieHeader(cookieNames.session, "", 0, cookieNames.secure),
      );
    }
    return redirectResponse(`/auth/login?returnTo=${encodeURIComponent(returnTo)}`, headers);
  }

  return jsonResponse(401, { error: "Authentication required." });
}
