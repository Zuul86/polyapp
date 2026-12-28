# Offline `localStorage` Persistence Fallback & Static Mode — Design Spec

## Intent & Why
Allow MiniAppHub (`Dashboard.Client`) to work fully as a standalone static site (e.g. on Netlify with no Azure Functions backend) or locally when `Dashboard.Api` is stopped — persisting Quick Launcher tiles, 3D Token Generator presets, and Bambu Print Monitor simulations in browser `localStorage` while eliminating failed `/api/*` console noise in static deployments.

## Goals
- **Browser `localStorage` fallback for reads, writes, and deletes:**
  - Quick Launcher tiles (`miniapp-offline-widgets`, seeded from `OfflineFallbackWidgets`)
  - 3D Token Generator presets (`miniapp-offline-tokens`, seeded from `CreateDefaultTokenPreset()`)
  - Bambu Print Monitor feed & simulator (`miniapp-offline-print-feed`, seeded from default Bambu Lab A1 fallback data)
- **Zero-error Static Mode:** Skip all `/api/*` HTTP calls and the 30-second health polling timer automatically when:
  - `UseStaticFallbackMode` is `true` in `wwwroot/appsettings.json`, OR
  - `ApiBaseUrl` is blank/whitespace, OR
  - The app is hosted on a non-loopback origin (e.g., `*.netlify.app`) while `ApiBaseUrl` still points to a loopback host (`localhost` / `127.0.0.1` / `::1`).
- **Clear Health Monitor UX in Static Mode:** [`HealthMonitorWidget`](../../src/Dashboard.Client/Components/Widgets/HealthMonitorWidget.razor) displays a clean **Static Mode** status (`Browser localStorage`) instead of `Unreachable`, and disables background polling.
- **Security & Error Fidelity:** Never mask HTTP `400`/`401`/`403` responses from a live backend — only fall back to `localStorage` in Static Mode or when the backend is genuinely unreachable (`HttpRequestException` with `StatusCode` null or `>= 500`, non-user-canceled timeout, or non-JSON SPA HTML response).
- **Resilient storage:** Wrap `localStorage` access in `try/catch` with an in-memory session cache so blocked storage (`SecurityError`), `QuotaExceededError`, or corrupted JSON never crashes the UI.

## Non-Goals & Anti-Goals
- **Non-goal:** Automatic bidirectional sync/reconciliation between `localStorage` and Azure Table Storage when a backend later comes online.
- **Anti-goal:** Replacing `DashboardApiClient` with a separate disconnected client or changing existing `Dashboard.Api` / Azure Table Storage behavior when a live API is configured and reachable.
- **Anti-goal:** Breaking existing `new DashboardApiClient(httpClient)` test constructors.

## Approaches Considered
1. **`ILocalFallbackStore` (`localStorage`) + `DashboardClientOptions` plugged into `DashboardApiClient` — *Selected***
   - Optional constructor parameters on `DashboardApiClient` keep all existing tests working and share all sorting/normalization/DTO logic between online and offline paths.
2. **Separate mock/static client implementation**
   - *Rejected:* Duplicates filtering, sorting, and `TokenPresetValidator.Normalize` logic and loses automatic runtime fallback when a configured local backend is temporarily stopped.
3. **IndexedDB wrapper**
   - *Rejected:* Unnecessary async schema/JS complexity for small JSON payloads that fit easily in `localStorage`.
