# Google Site-Wide Authentication & Allowlist Lockdown — Design Spec

## Intent & Why
Replace the unused Auth0 placeholder setup in MiniAppHub (`polyapp`) with **Google** as the sole authentication provider, securing the entire site (all static frontend assets/routes and all data API endpoints) so only an allowlist of Google email addresses can access the site or perform write actions, leaving **only** `GET /api/health` publicly open (plus existing `X-Webhook-Secret` MQTT telemetry pushes to `POST /api/print-status`).

## Goals
1. **True pre-load lockdown on Netlify:** Unauthenticated visitors cannot fetch `index.html`, `appsettings.json`, JS, CSS, or `.wasm` files. Non-allowlisted Google accounts get `403 Forbidden` before the Blazor app loads.
2. **Allowlist-only access everywhere:** All Blazor routes (`/`, `/private`, `/tools/token-generator`, `/not-found`) and all `Dashboard.Api` data endpoints require a verified Google account (`email_verified === true`) on the configured allowlist.
3. **Only `GET /api/health` stays open** (plus `X-Webhook-Secret` on `POST /api/print-status` for headless Home Assistant / BamBuddy MQTT pushes, and `X-Api-Key` when `DashboardApiKey` is configured).
4. **Defense-in-depth write gating:** Write actions are enforced at the Netlify Edge, in `ApiAuthGuard`, and in Blazor UI controls (`QuickLauncherWidget.razor`, `BambuPrintMonitorWidget.razor`, `TokenGenerator.razor`).
5. **Real cryptographic verification:** Replace the current Bearer-length stub in `ApiAuthGuard` with real RS256 Google ID token validation (Google OIDC JWKS) and HS256 Netlify Edge proxy JWT validation.
6. **Seamless Static Mode & local dev:** Works out of the box in Netlify Static Mode (`localStorage`), automatically switches to live `/api/*` proxying when `DASHBOARD_API_ORIGIN` is configured, and preserves zero-config local dev via `DevAuthStateProvider` on loopback hosts only.

## Non-Goals & Anti-Goals
- **Non-goal:** Multi-tenant user accounts or per-user isolated `UserItems` partitions (allowlisted users share the hub's data).
- **Non-goal:** Keeping Auth0 alongside Google (remove Auth0 options, `Authentication.razor`, `Microsoft.AspNetCore.Components.WebAssembly.Authentication`, and `AuthenticationService.js`).
- **Anti-goal:** Exposing secrets (`GOOGLE_CLIENT_SECRET`, `SESSION_SECRET`, `DASHBOARD_API_PROXY_SECRET`) or `ALLOWED_EMAILS` in any client bundle or `wwwroot/appsettings.json`.
- **Anti-goal:** Failing open on Netlify when auth env vars are missing, leaking `index.html` via SPA fallback, or wiping Static Mode `localStorage` data/themes on logout.

## Constraints
- `.NET 10.0` across all projects; must pass `dotnet build MiniAppHub.slnx --configuration Release -warnaserror` and `dotnet test MiniAppHub.slnx --configuration Release` with `0` warnings and `0` errors.
- Netlify Edge Function uses zero external npm/Deno packages (Web Platform APIs + `@netlify/edge-functions` types only), stays well within the 50 ms CPU limit, sets `onError: "fail"`, and never sets `cache: "manual"`.
- Preserve `MiniAppLayout` visual isolation for `/tools/token-generator` and the 4-theme dashboard system.

## Approaches Considered
1. **Approach A — Netlify Edge Function Google OAuth Gate + Verified `Dashboard.Api` *(Selected)***
   - Server-enforced Google OAuth 2.0 Authorization Code + PKCE + `client_secret` at the Netlify Edge, `HttpOnly` HMAC-SHA256 signed session cookies, server-side `ALLOWED_EMAILS`, same-origin `/auth/me` + optional `/api/*` proxy, and real RS256/HS256 verification in `Dashboard.Api`.
2. **Approach B — Direct Google Identity Services (GIS) in Blazor WASM + Verified `Dashboard.Api` *(Rejected)***
   - Host-agnostic, but static WASM files stay publicly downloadable, Static Mode has no server gate, allowlisted emails live in client config, and browser ID tokens expire every ~1 hour.
3. **Auth0 / OIDC Broker or Pure-Browser Blazor PKCE against Google *(Rejected)***
   - Adds an extra Auth0 vendor; pure-browser Blazor PKCE against Google fails because Google's token endpoint requires `client_secret` for Web OAuth clients.

## Architecture & Component Design

### 1. Netlify Edge Gate (`netlify/edge-functions/google-auth.ts`, `netlify/edge-functions/lib/auth-core.ts`, `netlify.toml`)
- **Routing & fail-closed config:** `export const config: Config = { path: "/*", onError: "fail" };` (no `excludedPath`, no `cache`). `netlify.toml` adds the JSON `$schema` and companion security headers (`X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Content-Security-Policy: frame-ancestors 'none'`, `Referrer-Policy: strict-origin-when-cross-origin`, `Cross-Origin-Opener-Policy: same-origin-allow-popups`, `Permissions-Policy: camera=(), geolocation=(), microphone=()`).
- **Netlify Runtime Env Vars (Functions scope in Netlify UI/CLI — never in `netlify.toml`):**
  - Required: `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` *(secret)*, `SESSION_SECRET` *(secret, `>= 32` chars)*, `ALLOWED_EMAILS` *(comma-separated)*.
  - Optional: `SESSION_TTL_SECONDS` *(default `43200` = 12h, clamped `300..604800`)*, `DASHBOARD_API_ORIGIN`, `DASHBOARD_API_PROXY_SECRET` *(secret, `>= 32` chars; required when `DASHBOARD_API_ORIGIN` is set)*, `GOOGLE_AUTH_DEV_BYPASS` *(`"true"` honored on loopback only)*.
  - Missing required env vars fail closed with `503 Service Unavailable` (never falling through to static files).
- **Cookies:**
  - HTTPS: `__Host-miniapp_session` and `__Host-miniapp_oauth` (`HttpOnly; Secure; SameSite=Lax; Path=/`, no `Domain`). Loopback HTTP (`netlify dev`): `miniapp_session` and `miniapp_oauth` without `Secure`.
  - HMAC-SHA256 signed payload (`{ sub, email, name, picture, iat, exp }`), verified with constant-time comparison; `ALLOWED_EMAILS` is re-checked on every request so removing an email + redeploying immediately revokes active sessions.
- **Route Handling (in order):**
  1. `GET /api/health` *(always open)*: If `DASHBOARD_API_ORIGIN` is set, proxies directly to `${DASHBOARD_API_ORIGIN}/api/health`. Otherwise returns a synthetic `200 OK` JSON health response (`{ status: "Healthy", service: "MiniAppHub Edge (Static Mode)", storageMode: "Browser localStorage", timestampUtc }`, `Cache-Control: no-store`) so it never falls through to `index.html`.
  2. `GET /auth/login`: Generates cryptographic `state`, `nonce`, and PKCE `code_verifier`/`code_challenge` (`S256`), validates relative `returnTo` (blocking `//`, backslashes, CR/LF, `/auth/`, and absolute URLs), sets 10-minute signed OAuth cookie, and `302` redirects to Google (`scope=openid email profile`, `prompt=select_account`).
  3. `GET /auth/callback`: Clears OAuth cookie, validates `state`, exchanges code + `code_verifier` + `GOOGLE_CLIENT_SECRET` at `https://oauth2.googleapis.com/token`, cryptographically verifies `id_token` RS256 signature against Google's JWKS (`https://www.googleapis.com/oauth2/v3/certs`, cached in memory with `kid` refresh), checks `iss`, `aud`, `exp`, `nbf`, `nonce`, `email_verified === true`, and `ALLOWED_EMAILS`. Non-allowlisted emails get a `403 Forbidden` HTML page with a "Try a different Google account" link to `/auth/login`; allowlisted emails receive the signed session cookie and redirect to `returnTo`.
  4. `POST /auth/logout` & `GET /auth/logout`:
     - `POST /auth/logout`: Validates same-origin (`Sec-Fetch-Site` in `["same-origin", "none"]` or `Origin === request.origin`; `403` otherwise), clears session/OAuth cookies, emits `Clear-Site-Data: "cookies", "cache"` *(intentionally omitting `"storage"` to preserve Static Mode `localStorage` tiles/presets/themes)* and `Cache-Control: no-store`, and renders a "Signed out" HTML page linking to `/auth/login`.
     - `GET /auth/logout`: Non-mutating confirmation page with a `POST /auth/logout` form (no cookie clearing on `GET`, preventing cross-site forced logout).
  5. `GET /auth/me`: `Cache-Control: no-store`, `Cross-Origin-Resource-Policy: same-origin`. Valid allowlisted session returns `200 OK` JSON `{ authenticated: true, authorized: true, email, name, picture, provider: "Google", expiresAtUtc, apiProxyEnabled }`; otherwise `401 Unauthorized` JSON.
  6. `/api/*` *(when `DASHBOARD_API_ORIGIN` is set)*: Allows `POST /api/print-status` carrying `X-Webhook-Secret` through to `Dashboard.Api` (stripping any incoming `X-Edge-Auth`); all other `/api/*` requests require a valid allowlisted session cookie (returning `401` JSON if missing, never redirecting), strip client `X-Edge-Auth`/`Authorization`/`Cookie`, attach a fresh 60-second HS256 `X-Edge-Auth` JWT signed with `DASHBOARD_API_PROXY_SECRET`, and proxy to `DASHBOARD_API_ORIGIN`.
  7. All other paths (`/*`): Require a valid allowlisted session cookie. On success, `return;` (`undefined`) so Netlify serves static files and `/* -> /index.html 200` SPA fallback without buffering `.wasm` in Deno. On failure: `302` to `/auth/login?returnTo=...` for HTML navigations, `401` (`Cache-Control: no-store`) for non-HTML/asset/fetch requests.

### 2. Azure Functions API (`src/Dashboard.Api`)
- **Packages:** Add `Microsoft.IdentityModel.JsonWebTokens` and `Microsoft.IdentityModel.Protocols.OpenIdConnect` (`8.26.0`) to `Dashboard.Api.csproj`.
- **Config (env vars / `local.settings.sample.json`):** Replace `Auth0__Authority` with `GoogleAuth__ClientId`, `GoogleAuth__AllowedEmails`, `GoogleAuth__EdgeProxySecret`, and optional `GoogleAuth__RequireAuth`. Retain `DashboardApiKey` (`X-Api-Key`) and `BambuWebhookSecret` (`X-Webhook-Secret`) using constant-time comparison (`CryptographicOperations.FixedTimeEquals` over SHA-256 digests).
- **`ApiAuthGuard`:**
  - Async `AuthorizeAsync(HttpRequest, CancellationToken)` returning `ApiAuthResult(IsAuthorized, StatusCode, Email, DenialReason)` with injectable `IConfigurationManager<OpenIdConnectConfiguration>` (defaults to Google OIDC discovery) for offline RSA tests.
  - Zero-config local bypass ONLY when all `GoogleAuth__*` vars are empty and `GoogleAuth__RequireAuth` is not `"true"`.
  - When auth is enabled, accepts: (1) constant-time `X-Api-Key`, (2) HS256 `X-Edge-Auth` JWT (`iss="miniapp-netlify-edge"`, `aud="dashboard-api"`, lifetime `<= 120s`, `email_verified="true"`, email in `GoogleAuth__AllowedEmails`), or (3) RS256 `Authorization: Bearer <google-id-token>` (`iss` in Google issuers, `aud=GoogleAuth__ClientId`, `email_verified="true"`, email in `GoogleAuth__AllowedEmails`). Invalid/missing credentials -> `401`; valid token with unverified or non-allowlisted email (or empty allowlist) -> `403`.
- **Endpoint Enforcement:**
  - `GET /api/health` (`HealthFunction.cs`): **Open / anonymous**.
  - All endpoints in `UserItemsFunctions.cs` (`GET`, `POST`, `PUT`, `DELETE`) and `GET /api/print-status` in `PrintMonitorFunctions.cs`: require `ApiAuthGuard` (`401`/`403`).
  - `POST /api/print-status`: accepts constant-time `X-Webhook-Secret` OR `ApiAuthGuard`.

### 3. Blazor WebAssembly Client (`src/Dashboard.Client`)
- **Cleanup:** Replace `Microsoft.AspNetCore.Components.WebAssembly.Authentication` with `Microsoft.AspNetCore.Components.Authorization` (`10.0.16`), remove `AuthenticationService.js` from `index.html`, delete `Auth0Options.cs` and `Pages/Authentication.razor`.
- **`GoogleAuthOptions` & `EdgeSessionAuthStateProvider`:**
  - Bound from `GoogleAuth` in `wwwroot/appsettings.json`. Non-loopback hosts ALWAYS use `EdgeSession` mode (`DevAuthFallback` is unconditionally disabled outside `localhost`/`127.0.0.1`/`::1`).
  - On startup in `EdgeSession` mode, `Program.cs` makes one `GET /auth/me` call to hydrate `EdgeSessionAuthStateProvider` (eliminating `<Authorizing>` flicker) and reads `apiProxyEnabled` to automatically switch `DashboardClientOptions` between Static Mode (`localStorage`) and live same-origin `/api/*` proxy mode (`StaticOnlyMode = false`).
- **Local Dev (`DevAuthStateProvider`):**
  - Defaults to `AuthorizedOwner` on loopback so `dotnet run` and new-tab `/tools/token-generator` (`MiniAppLayout`) work immediately, while the TopBar switcher (`Signed Out` / `Allowed User` / `Not Allowed`) and interactive quick-switch buttons in `App.razor`'s `<NotAuthorized>` card let developers test every state on any page.
- **Whole-Site & Write Gating:**
  - Single `"AllowedUser"` policy (`RequireAuthenticatedUser()` + `RequireRole("allowed-user")`) applied via `@attribute [Authorize(Policy = "AllowedUser")]` on `Home.razor`, `PrivateDashboard.razor`, `TokenGenerator.razor`, and `NotFound.razor`.
  - Write controls in `QuickLauncherWidget.razor`, `BambuPrintMonitorWidget.razor`, and `TokenGenerator.razor` are additionally wrapped in `<AuthorizeView Policy="AllowedUser">` with auth checks in write handlers.
  - Update `TopBar.razor` (`POST /auth/logout` form in live mode; `forceLoad` button for `/auth/login`) and `NavMenu.razor` (remove Auth0 branding; preserve both `/` and `/private` routes).

### 4. Testing, CI & Docs
- **`.NET` Tests (`tests/Dashboard.Tests/`):** Real RSA RS256 + HS256 JWT tests in `ApiAuthGuardTests`, updated `FunctionsTests` (verifying `401`/`403` on all `GET` and write endpoints, `200` on `/api/health`, and `X-Webhook-Secret` on `POST /api/print-status`), `GoogleAuthTests` (`GoogleAuthOptions`, `EdgeSessionAuthStateProvider`, `DevAuthStateProvider`, `DashboardClientOptions`), `SiteAuthGatingTests`, and updated bUnit layout/widget/page tests covering write gating.
- **Edge Function Tests (`tests/edge/google-auth-core.test.ts`):** Run via Node 22 native `node --test` (zero `package.json` / `npm install`), covering OAuth PKCE/state/nonce, open-redirect blocking, real WebCrypto RS256 Google ID token verification, allowlist & mid-session revocation, HMAC cookie signing/expiry/tampering, `/auth/me`, `/auth/logout` CSRF + `Clear-Site-Data`, `GET /api/health` (proxied & static), `/api/*` proxy `X-Edge-Auth` signing, and fail-closed `503`. Added as a step in `.github/workflows/ci-build.yml` alongside the existing `.NET 10` checks.
- **Docs:** Update `docs/architecture.md`, `docs/api-and-data-model.md`, `docs/local-dev-and-ci.md`, `docs/README.md`, and `.agents/rules/architecture-and-coding-standards.md`, and add `docs/google-auth-setup.md`.

## Resolved Design Decisions
1. **Static-Mode `GET /api/health`:** When `DASHBOARD_API_ORIGIN` is not set, Netlify Edge returns a synthetic `200 OK` JSON health response instead of falling through to `/* -> /index.html`.
2. **Automatic Static Mode ↔ Live API switching:** `GET /auth/me` returns `apiProxyEnabled` so setting `DASHBOARD_API_ORIGIN` + `DASHBOARD_API_PROXY_SECRET` in Netlify automatically switches Blazor from Static Mode to the `/api/*` Edge proxy with zero git/config edits.
3. **`GET /auth/logout` CSRF safety:** Only `POST /auth/logout` (with same-origin check) clears cookies / emits `Clear-Site-Data`; `GET /auth/logout` renders a confirmation button form.
4. **Local dev default identity:** `DevAuthStateProvider` defaults to `AuthorizedOwner` on `localhost`, with interactive switcher buttons in both `TopBar` and `<NotAuthorized>`.
5. **CI coverage for Edge auth:** Add a zero-dependency Node 22 `node --test tests/edge/google-auth-core.test.ts` step to `.github/workflows/ci-build.yml`.
