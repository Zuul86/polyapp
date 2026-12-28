# System Architecture (`MiniAppHub`)

## 1. High-Level Overview

**MiniAppHub** is a personal mini-app dashboard and 3D maker tool suite built on **.NET 10.0 (LTS)**. It combines a static-hosted **Blazor WebAssembly** frontend with a scale-to-zero **Azure Functions v4 (.NET 10 Isolated Worker)** backend and an **Azure Table Storage** persistence layer.

```
┌──────────────────────────────────────────────────────────────────────────┐
│                     Browser (Client-Side Execution)                      │
│                                                                          │
│  ┌────────────────────────────────────────────────────────────────────┐  │
│  │               src/Dashboard.Client (Blazor WASM net10.0)           │  │
│  │                                                                    │  │
│  │  • Shell Layout (Sidebar Nav + TopBar Auth State)                  │  │
│  │  • Protected Views ("/", "/private", "/tools/token-generator")     │  │
│  │  • Widgets: QuickLauncher, HealthMonitor, BambuPrintMonitor        │  │
│  │  • Auth: EdgeSessionAuthStateProvider (/auth/me) / Loopback Dev    │  │
│  │  • Mini-Apps ("/tools/token-generator")                            │  │
│  │      └── IJSObjectReference ──► Three.js + STLExporter + CSG       │  │
│  └───────────────────────────────┬────────────────────────────────────┘  │
└──────────────────────────────────┼───────────────────────────────────────┘
                                   │ HTTPS via Netlify Edge OAuth Gate (/api/*)
                                   ▼
┌──────────────────────────────────────────────────────────────────────────┐
│                 src/Dashboard.Api (Azure Functions v4 net10.0)           │
│                                                                          │
│  • HealthFunction        (GET /api/health — anonymous / always open)     │
│  • UserItemsFunctions    (GET/POST/PUT/DELETE /api/items/* — protected)  │
│  • PrintMonitorFunctions (GET/POST /api/print-status — protected)        │
│  • ApiAuthGuard          (RS256 Google JWT / HS256 X-Edge-Auth / Key)    │
└──────────────────────────────────┬───────────────────────────────────────┘
                                   │ IUserItemsRepository
                   ┌───────────────┴───────────────┐
                   ▼                               ▼
┌────────────────────────────────────┐   ┌─────────────────────────────────┐
│  TableStorageUserItemsRepository   │   │   InMemoryUserItemsRepository   │
│  Azure Table Storage (UserItems)   │   │  Automatic Local / CI Fallback  │
│  PartitionKey + RowKey / Chunked   │   │  Pre-seeded with default items  │
└────────────────────────────────────┘   └─────────────────────────────────┘
```

---

## 2. Solution Structure (`MiniAppHub.slnx`)

| Project | Path | Target | Responsibility |
| :--- | :--- | :--- | :--- |
| **Dashboard.Shared** | [src/Dashboard.Shared/Dashboard.Shared.csproj](../src/Dashboard.Shared/Dashboard.Shared.csproj) | `net10.0` | Shared DTO contracts (`UserItemDocument`, `WidgetConfigDto`, `PrintStatusDto`, `TokenPresetDto`, `HealthStatusDto`) and `PartitionKeys` constants. Zero UI or cloud-host dependencies. |
| **Dashboard.Api** | [src/Dashboard.Api/Dashboard.Api.csproj](../src/Dashboard.Api/Dashboard.Api.csproj) | `net10.0` | Azure Functions v4 Isolated Worker API. Implements HTTP endpoints, cryptographic authentication guard (`ApiAuthGuard`), and Azure Table Storage / In-Memory repository implementations. |
| **Dashboard.Client** | [src/Dashboard.Client/Dashboard.Client.csproj](../src/Dashboard.Client/Dashboard.Client.csproj) | `net10.0` | Standalone Blazor WebAssembly SPA deployed to Netlify behind the Google OAuth Edge Function. Hosts dashboard views, widgets, and client-side WebGL/Three.js mini-apps. |
| **Netlify Edge Auth** | [netlify/edge-functions/google-auth.ts](../netlify/edge-functions/google-auth.ts) | Deno Web APIs | Pre-load Google OAuth 2.0 + PKCE + email allowlist gate, HMAC-SHA256 `__Host-` session cookies, `/auth/me`, CSRF-safe `/auth/logout`, open `/api/health`, and optional HS256 `/api/*` proxy. |

---

## 3. Authentication & Authorization Model

See [google-auth-setup.md](./google-auth-setup.md) for setup instructions.

### Pre-Load Netlify Edge Gate (`netlify/edge-functions/google-auth.ts`)
- Runs on `path: "/*"` with `onError: "fail"` and zero external dependencies.
- Blocks unauthenticated access to all HTML, JS, CSS, `appsettings.json`, and `.wasm` assets before Blazor loads (`302` redirect to `/auth/login` for HTML navigations; `401` JSON for non-HTML/fetch requests).
- Non-allowlisted Google accounts receive `403 Forbidden` at the edge. `ALLOWED_EMAILS` is re-checked on every request so removing an email and redeploying immediately revokes active sessions.
- Leaves **only** `GET /api/health` publicly open (returning synthetic Static Mode JSON when `DASHBOARD_API_ORIGIN` is unset so `index.html` is never leaked via SPA fallback).
- Uses `POST /auth/logout` with CSRF checks and `Clear-Site-Data: "cookies", "cache"` (omitting `"storage"` so Static Mode `localStorage` data/themes persist). `GET /auth/logout` renders a non-mutating confirmation form.

### Frontend Authentication (`Dashboard.Client`)
Configured in [Program.cs](../src/Dashboard.Client/Program.cs), [GoogleAuthOptions.cs](../src/Dashboard.Client/Auth/GoogleAuthOptions.cs), and [wwwroot/appsettings.json](../src/Dashboard.Client/wwwroot/appsettings.json):

1. **Production Mode (`EdgeSessionAuthStateProvider`)**:
   - Always active on non-loopback hosts (`DevAuthStateProvider` is unconditionally disabled outside `localhost`/`127.0.0.1`/`::1`).
   - Fetches `GET /auth/me` once at startup to hydrate the `"AllowedUser"` authorization policy (`allowed-user` role) and reads `apiProxyEnabled` to automatically switch between Static Mode and the Edge `/api/*` proxy.
   - Sign In uses `Navigation.NavigateTo(..., forceLoad: true)` and Sign Out uses a native `<form method="post" action="/auth/logout">` so requests bypass Blazor SPA routing and hit the Edge Function.
2. **Local Development Fallback (`DevAuthStateProvider`)**:
   - Enabled only on loopback hosts when `GoogleAuth:UseDevAuthFallback` is `true` (defaulting to `AuthorizedOwner` so local `dotnet run` and new-tab `/tools/token-generator` launches work immediately).
   - Interactive switcher controls live in both [TopBar.razor](../src/Dashboard.Client/Layout/TopBar.razor) and [App.razor](../src/Dashboard.Client/App.razor)'s `<NotAuthorized>` card.
3. **Whole-Site & Write Gating**:
   - All pages (`Home`, `PrivateDashboard`, `TokenGenerator`, `NotFound`) require `[Authorize(Policy = GoogleAuthOptions.AllowedUserPolicy)]`.
   - Write controls in `QuickLauncherWidget`, `BambuPrintMonitorWidget`, and `TokenGenerator` are additionally wrapped in `<AuthorizeView Policy="AllowedUser">` with handler-level role checks.

### Backend Authentication Guard (`Dashboard.Api`)
Implemented in [ApiAuthGuard.cs](../src/Dashboard.Api/Auth/ApiAuthGuard.cs):
- **`GET /api/health`**: Open / anonymous.
- **All other endpoints (`GET`/`POST`/`PUT`/`DELETE /api/items/*`, `GET /api/print-status`)**: Protected by `ApiAuthGuard.AuthorizeAsync(req, cancellationToken)`:
  - Zero-config local bypass ONLY when all `GoogleAuth__*` vars are blank and `GoogleAuth__RequireAuth` is not `"true"`.
  - Accepts constant-time `X-Api-Key` (`DashboardApiKey`), short-lived HS256 `X-Edge-Auth` JWT (`GoogleAuth__EdgeProxySecret`, `iss="miniapp-netlify-edge"`, `aud="dashboard-api"`, max 120s lifetime), or RS256 Google ID token (`Authorization: Bearer`, `GoogleAuth__ClientId`, validated against Google OIDC JWKS).
  - Enforces `email_verified === true` and membership in `GoogleAuth__AllowedEmails` (returns `401` for invalid/missing credentials, `403` for unverified/non-allowlisted emails or empty allowlist).
- **Telemetry Ingestion (`POST /api/print-status`)**:
  - Accepts constant-time `X-Webhook-Secret` matching `BambuWebhookSecret` (for headless Home Assistant / BamBuddy MQTT bridges) OR `ApiAuthGuard.AuthorizeAsync`.

---

## 4. Client-Side 3D Engine Architecture (`/tools/token-generator`)

The 3D Token Generator mini-app executes 100% in the user's browser to eliminate server compute costs:
- **Blazor UI Layer**: [TokenGenerator.razor](../src/Dashboard.Client/Pages/TokenGenerator.razor) manages parametric state (`TokenPresetDto`) and preset persistence via `DashboardApiClient`.
- **JS Interop Layer**: Uses `.NET 10` `IJSObjectReference` module imports (`./js/tokenGeneratorInterop.js`) to drive:
  - `Three.js` WebGL viewport, lighting, camera, and `OrbitControls`.
  - Parametric cylinder/rim generation, curved polar rim text, and SVG/heightmap face embossing/engraving.
  - Horizontal split-body slicing at `Z = 0` with cylindrical alignment pins and clearance-compensated keyway sockets for support-free FDM printing.
  - Direct binary `.stl` export in the browser via `STLExporter`.

---

## 5. Dashboard Theme System & Mini-App Isolation

The dashboard shell (`MainLayout`) uses a pure CSS custom-property token architecture so themes can be swapped or expanded without introducing a Node build pipeline or affecting standalone mini-apps:

- **Token Contract & Cascade Layers**: [tokens.css](../src/Dashboard.Client/wwwroot/css/themes/tokens.css) declares `@layer base, theme;` and defines `--dash-*` semantic tokens (palette, `color-scheme`, typography, corner radii, border widths, shadows, surface textures, and button treatments) plus `@media (forced-colors: active)` fallbacks.
- **Built-In Themes**: One stylesheet per theme under `src/Dashboard.Client/wwwroot/css/themes/` (`midnight.css`, `paper.css`, `terminal.css`, `brutalist.css`), scoped under `.dashboard-themed[data-dashboard-theme="<id>"]`.
- **State, Persistence & Zero-FOUC**: [ThemeService.cs](../src/Dashboard.Client/Services/ThemeService.cs) and [themeInterop.js](../src/Dashboard.Client/wwwroot/js/themeInterop.js) persist the selected theme in `localStorage` (`miniapp-dashboard-theme`), synchronize `<meta name="color-scheme">`, and listen for cross-tab `storage` events. A synchronous inline `<script>` in [index.html](../src/Dashboard.Client/wwwroot/index.html) applies the stored theme before Blazor boots (skipping `/tools/*` routes).
- **Adding a New Theme**:
  1. Add a new CSS file under `src/Dashboard.Client/wwwroot/css/themes/<id>.css` overriding `--dash-*` under `.dashboard-themed[data-dashboard-theme="<id>"]`.
  2. Add a pre-hydration FOUC canvas rule for `html:not([data-miniapp-route="true"])[data-dashboard-theme="<id>"]` in [tokens.css](../src/Dashboard.Client/wwwroot/css/themes/tokens.css).
  3. Link the stylesheet and add the theme ID/color-scheme pair in [index.html](../src/Dashboard.Client/wwwroot/index.html) (and `COLOR_SCHEMES` in `themeInterop.js`).
  4. Register one `DashboardThemeDefinition` entry in `ThemeService.BuiltInThemes`.
- **Mini-App Isolation & New-Tab Launching**: Dashboard links to `/tools/*` mini-apps (`NavMenu`, `Home`, `PrivateDashboard`, `QuickLauncherWidget`) open in a new tab (`target="_blank" rel="noopener noreferrer"`). Standalone mini-apps (such as [TokenGenerator.razor](../src/Dashboard.Client/Pages/TokenGenerator.razor)) declare `@layout MiniAppLayout` ([MiniAppLayout.razor](../src/Dashboard.Client/Layout/MiniAppLayout.razor)), which omits `.dashboard-themed` and `data-dashboard-theme` so Bootstrap and each mini-app's independent styling stay completely insulated from dashboard themes.

---

## 6. Offline `localStorage` Fallback & Static-Only Mode

`Dashboard.Client` can run standalone without `Dashboard.Api` (for example, as a static Netlify deployment or when the local Functions host is stopped):

- **Browser Storage Fallback**: [BrowserLocalFallbackStore.cs](../src/Dashboard.Client/Services/BrowserLocalFallbackStore.cs) (`ILocalFallbackStore`) persists Quick Launcher tiles (`miniapp-offline-widgets`), 3D Token presets (`miniapp-offline-tokens`), and Bambu Print Monitor simulations (`miniapp-offline-print-feed`) in `window.localStorage` with an in-memory session cache if storage is blocked or full.
- **Automatic Static Mode**: [DashboardClientOptions.cs](../src/Dashboard.Client/Services/DashboardClientOptions.cs) activates `StaticOnlyMode` automatically when `UseStaticFallbackMode` is `true`, when `ApiBaseUrl` is blank, or when hosted on a non-loopback origin (e.g., `*.netlify.app`) while `ApiBaseUrl` still points to `localhost`. In Static Mode, `DashboardApiClient` skips all `/api/*` HTTP calls and `HealthMonitorWidget` displays **Static Mode (`Browser localStorage`)** without running the 30-second health timer.
- **Error Fidelity**: When a live backend is reachable, HTTP `400`/`401`/`403` responses are never masked by the local fallback.


