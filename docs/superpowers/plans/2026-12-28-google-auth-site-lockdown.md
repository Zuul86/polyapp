# Google Site-Wide Authentication & Allowlist Lockdown — Implementation Plan

> **For agentic workers:** Implemented task-by-task following the approved plan.

**Goal:** Replace placeholder Auth0 auth with **Approach A** (Netlify Edge Google OAuth 2.0 + PKCE + `HttpOnly` HMAC-SHA256 session cookie + real RS256/HS256 verification in `Dashboard.Api` + whole-site & write gating in Blazor WASM), restricting the entire site to an email allowlist and leaving **only** `GET /api/health` open (plus `X-Webhook-Secret` on `POST /api/print-status` and `X-Api-Key` when `DashboardApiKey` is set).

**Spec:** `docs/superpowers/specs/2026-12-28-google-auth-site-lockdown-design.md`

## Global Constraints
- Target `.NET 10.0` with `<Nullable>enable</Nullable>`, zero warnings/errors under `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`.
- Do NOT weaken `.github/workflows/ci-build.yml` compiler checks; keep all existing `.NET 10` restore/build/test/publish steps intact.
- Netlify Edge Function (`netlify/edge-functions/`) uses zero external npm/Deno dependencies (Web Platform APIs + `@netlify/edge-functions` types only), sets `onError: "fail"`, and never sets `cache: "manual"`.
- Keep all relative imports in `.ts` files explicit with `.ts` extension and avoid TS syntax unsupported by Node 22 native type stripping (`enum`, `namespace`, parameter properties).
- Never expose `GOOGLE_CLIENT_SECRET`, `SESSION_SECRET`, `DASHBOARD_API_PROXY_SECRET`, or `ALLOWED_EMAILS` in client code or `wwwroot/appsettings.json`.
- Preserve `MiniAppLayout` visual isolation for `/tools/token-generator`, the 4-theme CSS system, and Static Mode `localStorage` data/themes (logout emits `Clear-Site-Data: "cookies", "cache"` — omitting `"storage"`).
- Remove all Auth0 code, packages, scripts, config, and UI text from `src/` and `tests/`.

## Tasks
1. **Sync Branch & Commit Design Spec + Plan**
2. **Netlify Edge Google OAuth Gate (`netlify/edge-functions/lib/auth-core.ts`, `netlify/edge-functions/google-auth.ts`, `netlify.toml`, `tests/edge/google-auth-core.test.ts`)**
3. **Backend `ApiAuthGuard` Cryptographic Validation & Locking All Non-Health Endpoints (`src/Dashboard.Api/`, `tests/Dashboard.Tests/Api/`)**
4. **Blazor Client Google Auth Providers & `DashboardClientOptions` Edge Proxy Support (`src/Dashboard.Client/Auth/`, `Program.cs`, `DashboardClientOptions.cs`, `tests/Dashboard.Tests/Client/Auth/GoogleAuthTests.cs`)**
5. **Whole-Site Route Gating, Defense-in-Depth Write Gating, & Auth0 UI Removal (`App.razor`, `TopBar.razor`, `NavMenu.razor`, pages, widgets, bUnit tests)**
6. **CI Workflow, Documentation, Setup Runbook, & Final Full Verification**
