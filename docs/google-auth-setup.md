# Google Site-Wide Authentication Setup Guide

MiniAppHub (`polyapp`) locks down all frontend assets/routes and all `Dashboard.Api` data endpoints behind **Google OAuth 2.0 + email allowlist verification**, leaving only `GET /api/health` open (plus headless `X-Webhook-Secret` pushes to `POST /api/print-status` and `X-Api-Key` when `DashboardApiKey` is set).

This guide walks through configuring Google Cloud Console, Netlify Edge environment variables, optional live Azure Functions (`Dashboard.Api`) integration, verification checks, and local development.

---

## 1. Create a Google OAuth 2.0 Web Client

1. Open the [Google Cloud Console](https://console.cloud.google.com/) and select or create a project.
2. Configure the **OAuth consent screen** (External or Internal):
   - Add scopes: `openid`, `email`, `profile`.
   - If the app stays in **Testing** mode, add every email address from your allowlist as a **Test user**. (For long-lived personal use without 7-day refresh issues, note that web session cookies are issued by our Edge function for `SESSION_TTL_SECONDS`, or publish to **In production**.)
3. Go to **APIs & Services → Credentials → Create Credentials → OAuth client ID**:
   - Application type: **Web application**
   - Authorized JavaScript origins: `https://<your-site>.netlify.app` (and `http://localhost:8888` if using `netlify dev`)
   - Authorized redirect URIs:
     - `https://<your-site>.netlify.app/auth/callback`
     - `http://localhost:8888/auth/callback` *(optional, for local `netlify dev`)*
4. Copy the generated **Client ID** and **Client Secret**.

---

## 2. Configure Netlify Environment Variables

Set these variables in the Netlify UI (**Project configuration → Environment variables**) or via `netlify env:set` with the **Functions** scope (never put runtime secrets in `netlify.toml` or `wwwroot/appsettings.json`):

| Variable | Required | Secret? | Value / Purpose |
| :--- | :---: | :---: | :--- |
| `GOOGLE_CLIENT_ID` | Yes | No | OAuth 2.0 Web Client ID from Google Cloud Console. |
| `GOOGLE_CLIENT_SECRET` | Yes | **Yes** | OAuth 2.0 Client Secret (used only at the Netlify Edge during code exchange). |
| `SESSION_SECRET` | Yes | **Yes** | Random secret (`>= 32` characters) used to HMAC-SHA256 sign session & OAuth cookies. Generate with `openssl rand -base64 48`. |
| `ALLOWED_EMAILS` | Yes | Recommend | Comma-separated allowlist of verified Google email addresses (case-insensitive), e.g. `you@gmail.com,partner@gmail.com`. |
| `SESSION_TTL_SECONDS` | No | No | Session cookie lifetime in seconds (default `43200` = 12h, clamped `300..604800`). |
| `DASHBOARD_API_ORIGIN` | Optional | No | Base URL of your deployed Azure Functions app (e.g. `https://<app>.azurewebsites.net`). Leave blank for Static Mode (`localStorage`). |
| `DASHBOARD_API_PROXY_SECRET` | If `DASHBOARD_API_ORIGIN` set | **Yes** | Shared secret (`>= 32` characters) used to sign 60s HS256 `X-Edge-Auth` JWTs forwarded to `Dashboard.Api`. Generate with `openssl rand -base64 48`. |
| `GOOGLE_AUTH_DEV_BYPASS` | No | No | Set to `true` only for local loopback (`netlify dev`). Ignored on all non-loopback hosts. |

> **Fail-closed safety:** If any required variable is missing or `SESSION_SECRET` is shorter than 32 characters, the Netlify Edge Function returns `503 Service Unavailable` instead of serving static files.
>
> **Instant revocation:** Every request re-checks the session cookie's email against `ALLOWED_EMAILS`. Removing an email and triggering a redeploy immediately revokes active sessions for that address.
>
> **Secret-free deployments:** Mark `GOOGLE_CLIENT_SECRET`, `SESSION_SECRET`, and `DASHBOARD_API_PROXY_SECRET` as **Contains secret values** in Netlify (`netlify env:set --secret`).

Trigger a new Netlify deploy after saving environment variables so the Edge Function picks them up.

### Deployment via GitHub Actions
Merges to `main` deploy automatically through [.github/workflows/deploy-netlify.yml](../.github/workflows/deploy-netlify.yml) (also runnable manually via `workflow_dispatch`). Add these under GitHub **Settings → Secrets and variables → Actions**:
- `NETLIFY_AUTH_TOKEN` *(Secret)* — Netlify Personal Access Token.
- `NETLIFY_SITE_ID` *(Secret or Variable)* — Netlify Project/Site ID.

If your Netlify site also has native Git Continuous Deployment connected, stop/unlink Netlify's built-in Git builds (**Project configuration → Build & deploy → Continuous deployment → Stop builds**) so it does not trigger duplicate builds or overwrite GitHub Actions deploys.

---

## 3. Optional: Connect a Live Azure Functions Backend (`Dashboard.Api`)

You do **not** need to edit `wwwroot/appsettings.json` or commit environment-specific files to switch between Static Mode and a live API:

1. On Netlify, set `DASHBOARD_API_ORIGIN` (e.g. `https://my-hub-api.azurewebsites.net`) and `DASHBOARD_API_PROXY_SECRET`.
2. On your Azure Functions app (**Settings → Environment variables**), configure:
   - `GoogleAuth__ClientId`: same Google OAuth Client ID (for direct RS256 Bearer `id_token` verification if ever called directly)
   - `GoogleAuth__AllowedEmails`: same comma-separated email allowlist
   - `GoogleAuth__EdgeProxySecret`: **exact same secret** as Netlify's `DASHBOARD_API_PROXY_SECRET`
   - `GoogleAuth__RequireAuth`: `true`
   - `BambuWebhookSecret`: optional secret for headless Home Assistant / BamBuddy MQTT pushes via `X-Webhook-Secret`
   - `DashboardApiKey`: optional automation key via `X-Api-Key`
3. When `DASHBOARD_API_ORIGIN` and `DASHBOARD_API_PROXY_SECRET` are configured on Netlify, `GET /auth/me` automatically returns `"apiProxyEnabled": true`, causing Blazor WebAssembly to route `/api/*` requests through the same-origin Netlify Edge proxy (which strips any client-supplied `X-Edge-Auth`, `Authorization`, or `Cookie` headers and injects a fresh 60-second HS256 `X-Edge-Auth` JWT).

---

## 4. Verify the Deployed Site

Replace `https://<your-site>.netlify.app` with your production URL:

```bash
# 1. HTML navigation redirects to Google OAuth sign-in
curl -i -H "Accept: text/html" https://<your-site>.netlify.app/
# Expect: HTTP/2 302  Location: /auth/login?returnTo=%2F

# 2. Static assets and config cannot be downloaded unauthenticated
curl -i https://<your-site>.netlify.app/appsettings.json
# Expect: HTTP/2 401

# 3. Health endpoint stays publicly open (synthetic Static Mode JSON or proxied API health)
curl -i https://<your-site>.netlify.app/api/health
# Expect: HTTP/2 200  Cache-Control: no-store

# 4. GET /auth/logout does NOT clear cookies automatically (CSRF-safe form)
curl -i https://<your-site>.netlify.app/auth/logout
# Expect: HTTP/2 200 with <form method="post" action="/auth/logout">
```

In a browser:
1. Visit `/` → redirected to Google Sign-In.
2. Sign in with a **non-allowlisted** Google account → `403 Forbidden` HTML page before Blazor downloads.
3. Click **Try a different Google account**, sign in with an **allowlisted** account → loads MiniAppHub dashboard with your name/email in the top bar.
4. Click **Sign out** → clears cookies and cache (`Clear-Site-Data: "cookies", "cache"`), leaving Static Mode `localStorage` tiles, presets, and theme intact.

---

## 5. Local Development Workflow

- **Standard `.NET` local dev (`dotnet run` / `func start`):**
  - `Dashboard.Client` detects loopback (`localhost`, `127.0.0.1`, `::1`) and activates `DevAuthStateProvider` (defaulting to **Allowed User** so `/` and new-tab `/tools/token-generator` work immediately).
  - Use the **Auth Mode** switcher in the top bar (`Signed Out`, `Allowed User`, `Not Allowed`) — or the quick-switch buttons in the `<NotAuthorized>` card — to verify locked-out states.
  - Non-loopback hosts **always** force `EdgeSession` mode; `DevAuthStateProvider` can never activate in production.
  - `Dashboard.Api` permits local zero-config testing when all `GoogleAuth__*` settings are empty and `GoogleAuth__RequireAuth` is not `"true"`. To test JWT verification locally, populate `GoogleAuth__*` in `src/Dashboard.Api/local.settings.json`.
- **Testing the Netlify Edge Function locally:**
  - Run the automated suite anytime with Node 22:
    ```bash
    node --test tests/edge/google-auth-core.test.ts
    ```
  - Or run `netlify dev` with `GOOGLE_AUTH_DEV_BYPASS=true` (or real test OAuth credentials pointing to `http://localhost:8888/auth/callback`).
