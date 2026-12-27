# Offline `localStorage` Persistence Fallback & Static Mode Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Enable full read/write/delete persistence in browser `localStorage` when `Dashboard.Api` is unavailable or running in static-only mode, and skip `/api/*` network calls automatically on static hosts without a deployed API.

**Architecture:** Add `DashboardClientOptions` (static-mode resolution) and `ILocalFallbackStore` / `BrowserLocalFallbackStore` (resilient `IJSRuntime` `localStorage` wrapper with in-memory fallback) and wire them as optional dependencies into `DashboardApiClient` so online API calls stay primary, HTTP 400/401/403 auth/validation errors still surface, and offline/static mode transparently persists widgets, token presets, and print simulations locally. Update `HealthMonitorWidget` to show Static Mode without running its 30s HTTP timer, and guard `BambuPrintMonitorWidget` errors cleanly.

**Tech Stack:** .NET 10 Blazor WebAssembly, `System.Text.Json`, `IJSRuntime` (`window.localStorage`), xUnit + bUnit 2.15.

**Spec:** `docs/superpowers/specs/2026-12-26-offline-localstorage-fallback-design.md`

## Global Constraints

- Target `.NET 10` (`net10.0`, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`).
- Zero warnings under `dotnet build MiniAppHub.slnx --configuration Release -warnaserror`.
- Preserve `DashboardApiClient(HttpClient)` constructor compatibility for all existing tests.
- Never swallow HTTP 400/401/403 responses from a live backend (`TokenGeneratorTests.SavePreset_ShowsInlineError_WhenApiReturns401` must keep passing).
- Do NOT touch `Dashboard.Api` or `Dashboard.Shared`.

## Review Focus

1. **HTTP 401/403/400 from a live backend** — Must NOT silently fall back to `localStorage`; errors must propagate as before. (Pinned in Task 2)
2. **Corrupted JSON or blocked `localStorage` (`JSException` / `SecurityError` / `QuotaExceededError`)** — `BrowserLocalFallbackStore` must catch errors, fall back to in-memory session storage, and never throw into Blazor UI. (Pinned in Task 1)
3. **Netlify SPA rewrite (`200 text/html` instead of JSON)** — `Get*`, `Save*`, `Delete*`, and `PostPrintStatusAsync` must detect non-JSON/HTML responses and fall back to `localStorage`. (Pinned in Task 2)
4. **Loopback `ApiBaseUrl` on non-localhost host** — `DashboardClientOptions.Resolve("http://localhost:7071", "https://myapp.netlify.app/", false)` must activate `StaticOnlyMode = true`, while `("http://localhost:7071", "http://localhost:5215/", false)` stays `StaticOnlyMode = false`. (Pinned in Task 1)
5. **User-triggered `CancellationToken` vs offline fallback** — Passing an already-canceled `CancellationToken` must not mask cancellation as an offline save. (Pinned in Task 2)

---

### Task 1: `DashboardClientOptions`, `ILocalFallbackStore`, and `BrowserLocalFallbackStore`

**Files:**
- Create: `src/Dashboard.Client/Services/DashboardClientOptions.cs`
- Create: `src/Dashboard.Client/Services/ILocalFallbackStore.cs`
- Create: `src/Dashboard.Client/Services/BrowserLocalFallbackStore.cs`
- Modify: `src/Dashboard.Client/Program.cs`
- Modify: `src/Dashboard.Client/wwwroot/appsettings.json`
- Test: `tests/Dashboard.Tests/Client/LocalFallbackStoreTests.cs`

**Interfaces:**
- Produces:
  - `DashboardClientOptions { bool StaticOnlyMode { get; init; }; static DashboardClientOptions Resolve(string? apiBaseUrl, string? hostBaseAddress, bool useStaticFallbackMode); }`
  - `ILocalFallbackStore` (`GetAsync<T>`, `SetAsync<T>`, `RemoveAsync`)
  - `BrowserLocalFallbackStore(IJSRuntime jsRuntime) : ILocalFallbackStore`

- [ ] **Step 1: Write failing unit tests in `tests/Dashboard.Tests/Client/LocalFallbackStoreTests.cs`**
  - `Resolve_EnablesStaticMode_WhenFlagTrueOrApiBlankOrLoopbackApiOnRemoteHost`
  - `Resolve_KeepsApiMode_WhenLocalDevOrRemoteApiConfigured`
  - `BrowserLocalFallbackStore_RoundTripsJsonThroughLocalStorage`
  - `BrowserLocalFallbackStore_ReturnsDefault_WhenStoredJsonIsCorrupted`
  - `BrowserLocalFallbackStore_FallsBackToSessionMemory_WhenLocalStorageThrowsJSException`
- [ ] **Step 2: Run tests to verify RED**
- [ ] **Step 3: Implement `DashboardClientOptions`, `ILocalFallbackStore`, `BrowserLocalFallbackStore`, DI registration in `Program.cs`, and `"UseStaticFallbackMode": false` in `appsettings.json`**
- [ ] **Step 4: Run tests to verify GREEN**
- [ ] **Step 5: Commit**

---

### Task 2: Offline `localStorage` Read/Write/Delete Fallback & Static Mode in `DashboardApiClient`

**Files:**
- Modify: `src/Dashboard.Client/Services/DashboardApiClient.cs`
- Modify: `tests/Dashboard.Tests/Client/DashboardApiClientTests.cs`

**Interfaces:**
- Consumes: `ILocalFallbackStore`, `DashboardClientOptions` (Task 1)
- Produces:
  - `DashboardApiClient.IsStaticOnlyMode` (`bool`)
  - `HealthProbeResult.IsStaticMode` (`bool` optional parameter defaulting to `false` for compatibility)
  - Storage keys: `OfflineWidgetsStorageKey = "miniapp-offline-widgets"`, `OfflineTokensStorageKey = "miniapp-offline-tokens"`, `OfflinePrintFeedStorageKey = "miniapp-offline-print-feed"`.
  - Full offline/static persistence for `GetWidgetsAsync`/`SaveWidgetAsync`/`DeleteWidgetAsync`, `GetTokenPresetsAsync`/`SaveTokenPresetAsync`/`DeleteTokenPresetAsync`, and `GetPrintMonitorFeedAsync`/`PostPrintStatusAsync`.

- [ ] **Step 1: Write failing unit tests in `tests/Dashboard.Tests/Client/DashboardApiClientTests.cs`**
  - `StaticOnlyMode_SkipsAllHttpRequests_AndPersistsWidgetsTokensAndPrintStatusInLocalStore`
  - `OfflineFallback_PersistsWidgetSaveAndDelete_WhenApiThrowsHttpRequestException`
  - `OfflineFallback_PersistsTokenPresetSaveAndDelete_WhenApiOfflineOrReturnsHtml`
  - `OfflineFallback_UpdatesPrintFeed_WhenPostPrintStatusOffline`
  - `LiveBackendAuthAndValidationErrors_AreNotMaskedByLocalFallback` (401/403/400 throw on save, return false on delete)
- [ ] **Step 2: Run tests to verify RED**
- [ ] **Step 3: Implement offline CRUD & static-only mode in `DashboardApiClient.cs`**
- [ ] **Step 4: Run tests to verify GREEN**
- [ ] **Step 5: Commit**

---

### Task 3: Static-Mode UX in `HealthMonitorWidget` & `BambuPrintMonitorWidget` + Docs & Verification

**Files:**
- Modify: `src/Dashboard.Client/Components/Widgets/HealthMonitorWidget.razor`
- Modify: `src/Dashboard.Client/Components/Widgets/BambuPrintMonitorWidget.razor`
- Modify: `src/Dashboard.Client/wwwroot/css/app.css` (`.health-status-banner.static-mode` style using `--dash-accent-*` tokens)
- Modify: `tests/Dashboard.Tests/Client/Widgets/HealthMonitorWidgetTests.cs`
- Modify: `tests/Dashboard.Tests/Client/Widgets/BambuPrintMonitorWidgetTests.cs`
- Modify: `docs/architecture.md`

**Interfaces:**
- Consumes: `DashboardApiClient.IsStaticOnlyMode`, `HealthProbeResult.IsStaticMode` (Task 2)

- [ ] **Step 1: Write failing bUnit tests**
  - `HealthMonitorWidgetTests.RendersStaticModeBanner_AndSkipsHttpRequests_WhenStaticOnlyModeEnabled`
  - `BambuPrintMonitorWidgetTests.SimulateMqttPush_UpdatesFeedLocally_WhenApiOffline`
- [ ] **Step 2: Run tests to verify RED**
- [ ] **Step 3: Update `HealthMonitorWidget.razor`, `BambuPrintMonitorWidget.razor`, `app.css`, and `docs/architecture.md`**
- [ ] **Step 4: Run full Release `-warnaserror` build, full Release test suite, `dotnet publish`, and live browser check (verifying adding/deleting a tile and saving a token preset persist across reload with NO backend running!)**
- [ ] **Step 5: Commit, whole-branch review, fix pass if needed, and present finishing menu**
