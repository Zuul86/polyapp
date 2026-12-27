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
│  │  • Public View ("/") & Protected Private View ("/private")         │  │
│  │  • Widgets: QuickLauncher, HealthMonitor, BambuPrintMonitor        │  │
│  │  • Mini-Apps ("/tools/token-generator")                            │  │
│  │      └── IJSObjectReference ──► Three.js + STLExporter + CSG       │  │
│  └───────────────────────────────┬────────────────────────────────────┘  │
└──────────────────────────────────┼───────────────────────────────────────┘
                                   │ HTTPS REST (JSON / System.Text.Json)
                                   ▼
┌──────────────────────────────────────────────────────────────────────────┐
│                 src/Dashboard.Api (Azure Functions v4 net10.0)           │
│                                                                          │
│  • HealthFunction        (GET /api/health)                               │
│  • UserItemsFunctions    (GET/POST/DELETE /api/items/{partitionKey}/...) │
│  • PrintMonitorFunctions (GET/POST /api/print-status)                    │
│  • ApiAuthGuard          (Bearer JWT / X-Dev-Auth / X-Print-Api-Key)     │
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
| **Dashboard.Api** | [src/Dashboard.Api/Dashboard.Api.csproj](../src/Dashboard.Api/Dashboard.Api.csproj) | `net10.0` | Azure Functions v4 Isolated Worker API. Implements HTTP endpoints, authentication guard (`ApiAuthGuard`), and Azure Table Storage / In-Memory repository implementations. |
| **Dashboard.Client** | [src/Dashboard.Client/Dashboard.Client.csproj](../src/Dashboard.Client/Dashboard.Client.csproj) | `net10.0` | Standalone Blazor WebAssembly SPA deployed to Netlify. Hosts dashboard views, widgets, Auth0 OIDC integration, and client-side WebGL/Three.js mini-apps. |

---

## 3. Authentication & Authorization Model

### Frontend Authentication (`Dashboard.Client`)
Configured in [Program.cs](../src/Dashboard.Client/Program.cs) and [wwwroot/appsettings.json](../src/Dashboard.Client/wwwroot/appsettings.json):

1. **Production Mode (Auth0 OIDC)**:
   - Uses `Microsoft.AspNetCore.Components.WebAssembly.Authentication` (`AddOidcAuthentication`) when `UseDevAuthFallback` is `false` and `Auth0:Authority` + `Auth0:ClientId` are configured.
   - Requests `openid profile email` scopes and validates the `"PrivateAccess"` authorization policy (requiring an authenticated user matching `AllowedPrivateEmail` or role `"admin"` / `"owner"`).
2. **Local Development Fallback (`DevAuthStateProvider`)**:
   - Enabled when `"UseDevAuthFallback": true` in `wwwroot/appsettings.json` (or when Auth0 credentials are placeholders).
   - Registered as [DevAuthStateProvider.cs](../src/Dashboard.Client/Auth/DevAuthStateProvider.cs), allowing instant interactive toggling in [TopBar.razor](../src/Dashboard.Client/Layout/TopBar.razor) between **Public Guest** and **Authenticated Owner (`dev-owner@local.test`)** without external OIDC redirects.

### Backend Mutation Guard (`Dashboard.Api`)
Implemented in [ApiAuthGuard.cs](../src/Dashboard.Api/Auth/ApiAuthGuard.cs):
- **Read Endpoints (`GET`)**: Open to allow the public dashboard to display health status, public launcher tiles, print progress, and shared presets.
- **Write Endpoints (`POST`, `DELETE`)**: Protected by `ApiAuthGuard.IsAuthorizedForMutation(req, configuration)`:
  - Accepts a valid `Authorization: Bearer <jwt>` header.
  - In local development (`AllowDevAuthBypass` defaults to `true`), also accepts `X-Dev-Auth: true`.
- **Telemetry Ingestion (`POST /api/print-status`)**:
  - Accepts either standard mutation auth (`Bearer` / `X-Dev-Auth`) or a dedicated `X-Print-Api-Key` header matching `PrintMonitorApiKey` for headless Home Assistant / BamBuddy MQTT bridges.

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


