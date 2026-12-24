# Shared Model Cleanup & Automated Test Suite Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Remove the 6 unreferenced legacy model files from `Dashboard.Shared`, add an xUnit + bUnit automated test suite (`tests/Dashboard.Tests`) covering Shared, API, Client service, and Blazor widgets, and wire `dotnet test` into GitHub Actions CI.

**Architecture:** One `net10.0` test project (`tests/Dashboard.Tests`) added to `MiniAppHub.slnx` using xUnit for unit tests (`Dashboard.Shared`, `Dashboard.Api`, `DashboardApiClient`) and bUnit 2.x (`BunitContext`) for Blazor widget component tests (`QuickLauncherWidget`, `HealthMonitorWidget`, `BambuPrintMonitorWidget`). Environment-variable-dependent tests are isolated in a non-parallel xUnit collection that restores original env values on dispose.

**Tech Stack:** .NET 10.0, xUnit, bUnit 2.x (`BunitContext`), `Microsoft.AspNetCore.Http.DefaultHttpContext`, GitHub Actions.

**Spec:** `docs/superpowers/specs/2026-12-24-tests-and-shared-cleanup-design.md`

## Global Constraints

- Target framework is `net10.0` with `<Nullable>enable</Nullable>` and `<ImplicitUsings>enable</ImplicitUsings>`.
- Every build must pass `dotnet build MiniAppHub.slnx --configuration Release -warnaserror` with `0 Warning(s)` and `0 Error(s)`.
- Do not modify existing public API routes, JSON property names, or weaken `.github/workflows/ci-build.yml`.
- Blazor WASM publish (`dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release --no-build --output <temp>`) must continue to succeed.
- Repo-relative paths only; PowerShell-compatible commands on Windows.

## Review Focus

1. **Environment variable bleed across auth tests:** `ApiAuthGuard` and `PrintMonitorFunctions` read process-level env vars (`Auth0__Authority`, `DashboardApiKey`, `BambuWebhookSecret`); concurrent or uncleaned tests can cause cross-test flakiness. Pinned in Task 3 via `[Collection("EnvironmentVariables")]` (`DisableParallelization = true`) and `IDisposable` cleanup.
2. **Offline / malformed-JSON resilience in `DashboardApiClient`:** When `Dashboard.Api` throws `HttpRequestException`, returns `500`, or returns invalid JSON, `ProbeHealthAsync`, `GetWidgetsAsync`, and `GetPrintMonitorFeedAsync` must return safe fallback values instead of throwing. Pinned in Task 4.
3. **Case-insensitive partition keys & malformed payloads in `UserItemsFunctions`:** Mixed-case partition keys (`"Widgets"`) must succeed, while unknown partition keys, invalid JSON, and JSON arrays (`"[1,2,3]"`) must return `400 Bad Request`. Pinned in Task 3.
4. **Public vs. Private tile isolation in `QuickLauncherWidget`:** When `IncludePrivate="false"`, private tiles must never appear, the "Private Tile" checkbox must not render in the Add Tile form, and newly saved tiles must have `IsPrivate == false`. Pinned in Task 5.
5. **Clean timer disposal in `HealthMonitorWidget`:** `HealthMonitorWidget` starts a 30s `PeriodicTimer` on init; disposing `BunitContext` must cancel and dispose it without exceptions or hanging. Pinned in Task 5.

---

### Task 1: Remove Unused Legacy Shared Models

**Files:**
- Delete: `src/Dashboard.Shared/Models/AuthConstants.cs`
- Delete: `src/Dashboard.Shared/Models/CosmosModels.cs`
- Delete: `src/Dashboard.Shared/Models/HealthModels.cs`
- Delete: `src/Dashboard.Shared/Models/PrintMonitorModels.cs`
- Delete: `src/Dashboard.Shared/Models/WidgetModels.cs`
- Delete: `src/Dashboard.Shared/Models/TokenGeneratorModels.cs`

**Interfaces:**
- Consumes: Existing `src/Dashboard.Shared/Models/{CosmosDocument,HealthStatusDto,PrintStatusDto,WidgetConfigDto,TokenPresetDto}.cs`.
- Produces: Clean `Dashboard.Shared.Models` namespace containing only the active DTO contracts.

- [ ] **Step 1: Delete the 6 unreferenced model files**

Remove:
- `src/Dashboard.Shared/Models/AuthConstants.cs`
- `src/Dashboard.Shared/Models/CosmosModels.cs`
- `src/Dashboard.Shared/Models/HealthModels.cs`
- `src/Dashboard.Shared/Models/PrintMonitorModels.cs`
- `src/Dashboard.Shared/Models/WidgetModels.cs`
- `src/Dashboard.Shared/Models/TokenGeneratorModels.cs`

- [ ] **Step 2: Verify zero-warning Release build**

Run: `dotnet build MiniAppHub.slnx --configuration Release -warnaserror`
Expected: `Build succeeded.` with `0 Warning(s)` and `0 Error(s)`.

- [ ] **Step 3: Commit**

```powershell
git add -A src/Dashboard.Shared/Models
git commit -m "chore(shared): remove unused legacy PR 1 model files"
```

---

### Task 2: Scaffold `tests/Dashboard.Tests` and Shared Contract Tests

**Files:**
- Create: `tests/Dashboard.Tests/Dashboard.Tests.csproj`
- Create: `tests/Dashboard.Tests/Shared/SharedModelsTests.cs`
- Modify: `MiniAppHub.slnx`

**Interfaces:**
- Consumes: `Dashboard.Shared.Models` (`PartitionKeys`, `HealthStatusDto`, `WidgetConfigDto`, `PrintStatusDto`, `PrintMonitorFeedDto`, `TokenPresetDto`).
- Produces: `tests/Dashboard.Tests/Dashboard.Tests.csproj` referenced in `MiniAppHub.slnx` with `xUnit`, `bunit`, and project references to `Dashboard.Shared`, `Dashboard.Api`, and `Dashboard.Client`.

- [ ] **Step 1: Create `tests/Dashboard.Tests/Dashboard.Tests.csproj` and register it in `MiniAppHub.slnx`**

Create `tests/Dashboard.Tests/Dashboard.Tests.csproj` with:
- `<Project Sdk="Microsoft.NET.Sdk">`
- `<TargetFramework>net10.0</TargetFramework>`, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, `<IsPackable>false</IsPackable>`, `<IsTestProject>true</IsTestProject>`
- Package references:
  - `Microsoft.NET.Test.Sdk` (`17.14.1` or latest compatible `net10.0` GA)
  - `xunit` (`2.9.3`)
  - `xunit.runner.visualstudio` (`3.1.0`)
  - `bunit` (`2.15.2` or latest `2.x` compatible with `net10.0`)
- Project references to `..\..\src\Dashboard.Shared\Dashboard.Shared.csproj`, `..\..\src\Dashboard.Api\Dashboard.Api.csproj`, and `..\..\src\Dashboard.Client\Dashboard.Client.csproj`.
- Add `<Folder Name="/tests/"><Project Path="tests/Dashboard.Tests/Dashboard.Tests.csproj" /></Folder>` to `MiniAppHub.slnx`.

*(Note: If referencing both `Dashboard.Api` and `Dashboard.Client` from one `.csproj` causes an MSBuild/NuGet conflict under `-warnaserror`, split cleanly into `tests/Dashboard.Api.Tests` and `tests/Dashboard.Client.Tests` and document the split in the commit message.)*

- [ ] **Step 2: Write `tests/Dashboard.Tests/Shared/SharedModelsTests.cs`**

Cover:
- `PartitionKeys_All_ContainsExpectedKeysCaseInsensitively`: asserts `PartitionKeys.All` contains `"tokens"`, `"widgets"`, `"print-history"`, accepts `"WIDGETS"`, and rejects `"unknown"`.
- `WidgetConfigDto_JsonRoundTrip_PreservesCamelCaseContract`: serializes a `WidgetConfigDto`, verifies JSON property names (`"id"`, `"partitionKey"`, `"title"`, `"url"`, `"isPrivate"`, `"isInternal"`, `"sortOrder"`), and deserializes back equal.
- `PrintMonitorFeedDto_JsonRoundTrip_PreservesCurrentAndRecentJobs`: round-trips a `PrintMonitorFeedDto` with `FilamentSlots` and verifies values.
- `TokenPresetDto_JsonRoundTrip_PreservesFaceReliefAndSplitBodyDefaults`: round-trips a `TokenPresetDto` and verifies `PartitionKey == PartitionKeys.Tokens`, `DiameterMm == 40.0`, `FrontFace`, `BackFace`, and `SplitBody` (`PinCount == 2`, `ClearanceToleranceMm == 0.2`).
- `HealthStatusDto_JsonRoundTrip_PreservesExpectedDefaults`: verifies default `Status == "Healthy"`, `Service == "Dashboard.Api"`, `StorageMode == "InMemoryFallback"`.

- [ ] **Step 3: Restore, build with `-warnaserror`, and run tests**

Run: `dotnet restore MiniAppHub.slnx; dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror; dotnet test MiniAppHub.slnx --configuration Release --no-build`
Expected: `0 Warning(s)`, `0 Error(s)`, all `SharedModelsTests` pass.

- [ ] **Step 4: Commit**

```powershell
git add MiniAppHub.slnx tests/Dashboard.Tests
git commit -m "test: scaffold Dashboard.Tests project and add shared contract tests"
```

---

### Task 3: Add `Dashboard.Api` Unit Tests (Repository, Auth Guard, Functions)

**Files:**
- Create: `tests/Dashboard.Tests/Api/EnvironmentVariableCollection.cs`
- Create: `tests/Dashboard.Tests/Api/InMemoryUserItemsRepositoryTests.cs`
- Create: `tests/Dashboard.Tests/Api/ApiAuthGuardTests.cs`
- Create: `tests/Dashboard.Tests/Api/FunctionsTests.cs`

**Interfaces:**
- Consumes: `InMemoryUserItemsRepository`, `ApiAuthGuard`, `HealthFunction`, `UserItemsFunctions`, `PrintMonitorFunctions`, `PartitionKeys`, `PrintStatusDto`, `PrintMonitorFeedDto`, `HealthStatusDto`.
- Produces: `EnvironmentVariableCollection` (`[CollectionDefinition("EnvironmentVariables", DisableParallelization = true)]`) and comprehensive API unit tests.

- [ ] **Step 1: Create `EnvironmentVariableCollection.cs` with a `ScopedEnvironmentVariables` helper**

Define `[CollectionDefinition("EnvironmentVariables", DisableParallelization = true)] public sealed class EnvironmentVariableCollection;` and an internal `ScopedEnvironmentVariables : IDisposable` helper that captures prior values of given keys, sets new values (or `null` to clear), and restores all prior values in `Dispose()`.

- [ ] **Step 2: Write `InMemoryUserItemsRepositoryTests.cs`**

Cover:
- `Constructor_SeedsDefaultWidgetsTokenPresetAndPrintHistory`: verifies seeded counts in `"widgets"`, `"tokens"`, and `"print-history"`, and `StorageMode == "InMemoryFallback"`.
- `ListByPartitionAsync_OrdersBySortOrderThenUpdatedAtDesc`: inserts items with explicit `sortOrder` and verifies ascending `sortOrder` order.
- `UpsertAsync_GeneratesIdNormalizesPartitionKeyAndStampsUpdatedAtUtc`: upserts a JSON object without `"id"` under `"WIDGETS"`, verifies returned element has non-empty `"id"`, `"partitionKey" == "widgets"`, and parseable `"updatedAtUtc"`.
- `UpsertGetDelete_Lifecycle_WorksEndToEnd`: upserts with explicit `"id"`, fetches via `GetByIdAsync`, deletes via `DeleteAsync` (`true`), second delete returns `false`, subsequent `GetByIdAsync` returns `null`.

- [ ] **Step 3: Write `ApiAuthGuardTests.cs` (decorated with `[Collection("EnvironmentVariables")]`)**

Cover:
- `IsWriteAuthorized_AllowsRequest_WhenAuth0AuthorityIsNotConfigured`
- `IsWriteAuthorized_DeniesRequest_WhenAuth0AuthorityConfiguredAndNoCredentials` (returns `false`, non-empty `denialReason`)
- `IsWriteAuthorized_AllowsRequest_WithValidBearerToken` (`Authorization: Bearer <token-longer-than-10-chars>`)
- `IsWriteAuthorized_DeniesRequest_WithShortOrMalformedBearerToken` (`Authorization: Bearer short`)
- `IsWriteAuthorized_AllowsRequest_WithMatchingApiKey` (`DashboardApiKey` env var + `X-Api-Key` header)
- `IsWriteAuthorized_DeniesRequest_WithMismatchedApiKey`

- [ ] **Step 4: Write `FunctionsTests.cs` (decorated with `[Collection("EnvironmentVariables")]`)**

Using `DefaultHttpContext` and `NullLogger<T>.Instance`:
- `HealthFunction`: `Run_ReturnsOkWithHealthyPayloadAndRepositoryStorageMode`.
- `UserItemsFunctions`:
  - `ListByPartitionAsync_ReturnsBadRequest_ForUnknownPartitionKey`
  - `ListByPartitionAsync_AcceptsMixedCasePartitionKey` (`"Widgets"`)
  - `ListByPartitionAsync_FiltersPrivateWidgets_WhenIncludePrivateIsFalse`
  - `GetByIdAsync_ReturnsNotFound_WhenMissing` and `ReturnsOk_WhenPresent`
  - `UpsertAsync_ReturnsUnauthorized_WhenAuthGuardDenies`
  - `UpsertAsync_ReturnsBadRequest_ForInvalidJson` and `ForJsonArrayBody` (`"[1,2,3]"`)
  - `UpsertAsync_PersistsAndReturnsOk_ForValidJsonObject`
  - `DeleteAsync_ReturnsNoContent_WhenDeleted` and `ReturnsNotFound_WhenMissing`
- `PrintMonitorFunctions`:
  - `GetStatusAsync_SeparatesCurrentFromRecentJobs` (`current.Id == "print-latest"`, `recentJobs` excludes `"print-latest"`)
  - `IngestStatusAsync_AllowsWebhookSecret_WhenAuth0Configured` (`BambuWebhookSecret` + `X-Webhook-Secret` header)
  - `IngestStatusAsync_ReturnsUnauthorized_WhenSecretMissingAndAuth0Configured`
  - `IngestStatusAsync_UpdatesLatestAndAppendsHistoryEntry`
  - `IngestStatusAsync_ReturnsBadRequest_ForInvalidJson`

- [ ] **Step 5: Build with `-warnaserror` and run tests**

Run: `dotnet build MiniAppHub.slnx --configuration Release -warnaserror; dotnet test MiniAppHub.slnx --configuration Release --no-build`
Expected: `0 Warning(s)`, `0 Error(s)`, all API tests pass.

- [ ] **Step 6: Commit**

```powershell
git add tests/Dashboard.Tests/Api
git commit -m "test(api): add unit tests for repository, ApiAuthGuard, and HTTP functions"
```

---

### Task 4: Add `DashboardApiClient` Unit Tests

**Files:**
- Create: `tests/Dashboard.Tests/Client/StubHttpMessageHandler.cs`
- Create: `tests/Dashboard.Tests/Client/DashboardApiClientTests.cs`

**Interfaces:**
- Consumes: `DashboardApiClient`, `HealthProbeResult`, `HealthStatusDto`, `WidgetConfigDto`, `PrintMonitorFeedDto`, `PrintStatusDto`, `TokenPresetDto`.
- Produces: `StubHttpMessageHandler` (reusable in Task 5 bUnit widget tests) allowing per-request delegate responses and capturing sent `HttpRequestMessage`s (method, URI, body).

- [ ] **Step 1: Create `tests/Dashboard.Tests/Client/StubHttpMessageHandler.cs`**

Implement `internal sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler` with:
- `public List<(HttpMethod Method, Uri? RequestUri, string? Body)> Requests { get; } = [];`
- Records each request (reading string content if present) before invoking `handler`.
- Convenience helper `JsonResponse(object payload, HttpStatusCode status = HttpStatusCode.OK)`.

- [ ] **Step 2: Write `tests/Dashboard.Tests/Client/DashboardApiClientTests.cs`**

Cover:
- `ProbeHealthAsync_ReturnsOnlineWithPayload_WhenApiReturns200`
- `ProbeHealthAsync_ReturnsOfflineWithError_WhenHttpRequestThrows`
- `GetWidgetsAsync_ReturnsOrderedApiWidgets_AndRequestsIncludePrivateQueryParam`
- `GetWidgetsAsync_ReturnsPublicOnlyFallback_WhenApiOfflineAndIncludePrivateFalse`
- `GetWidgetsAsync_ReturnsAllFallback_WhenApiOfflineAndIncludePrivateTrue`
- `GetWidgetsAsync_FallsBackGracefully_WhenApiReturnsInvalidJson`
- `SaveWidgetAsync_PostsToWidgetsPartition_AndReturnsSavedDto`
- `DeleteWidgetAsync_SendsDeleteWithEscapedId_AndReturnsStatusSuccess`
- `GetPrintMonitorFeedAsync_ReturnsApiFeed_WhenOnline`
- `GetPrintMonitorFeedAsync_ReturnsFallbackFeed_WhenApiThrowsHttpRequestException`
- `GetItemsAsync_AndUpsertItemAsync_WorkForTokenPresetsPartition`

- [ ] **Step 3: Build with `-warnaserror` and run tests**

Run: `dotnet build MiniAppHub.slnx --configuration Release -warnaserror; dotnet test MiniAppHub.slnx --configuration Release --no-build`
Expected: `0 Warning(s)`, `0 Error(s)`, all `DashboardApiClientTests` pass.

- [ ] **Step 4: Commit**

```powershell
git add tests/Dashboard.Tests/Client
git commit -m "test(client): add DashboardApiClient happy-path and offline fallback tests"
```

---

### Task 5: Add bUnit Component Tests for Core Dashboard Widgets

**Files:**
- Create: `tests/Dashboard.Tests/Client/Widgets/QuickLauncherWidgetTests.cs`
- Create: `tests/Dashboard.Tests/Client/Widgets/HealthMonitorWidgetTests.cs`
- Create: `tests/Dashboard.Tests/Client/Widgets/BambuPrintMonitorWidgetTests.cs`

**Interfaces:**
- Consumes: `BunitContext` (`bunit` 2.x), `StubHttpMessageHandler` from Task 4, `DashboardApiClient`, `QuickLauncherWidget`, `HealthMonitorWidget`, `BambuPrintMonitorWidget`.
- Produces: Component test coverage for all 3 dashboard widgets.

- [ ] **Step 1: Write `QuickLauncherWidgetTests.cs` inheriting `BunitContext`**

Register `DashboardApiClient` backed by `StubHttpMessageHandler`:
- `RendersOnlyPublicTiles_AndHidesPrivateCheckbox_WhenIncludePrivateIsFalse`: renders with `p => p.Add(w => w.IncludePrivate, false)`, verifies public tiles render, private tiles do not render, clicking `+ Add Tile` opens the form without `.private-checkbox-label`.
- `FiltersTiles_WhenSearchInputChanges`: triggers `Input("Token")` on `input.launcher-search` and asserts only matching tiles remain rendered.
- `SavesNewTile_AndRefreshesGrid_WhenFormSubmitted`: opens Add Tile form with `IncludePrivate = false`, fills Title + URL, clicks save button, verifies `POST api/items/widgets` payload has `IsPrivate == false` and `IsInternal == true` for `/tools/custom`, and verifies the refreshed list renders the new tile.
- `ShowsPrivateBadgeAndCheckbox_WhenIncludePrivateIsTrue`: renders with `IncludePrivate = true`, verifies private tile renders with `.tile-lock-badge` and Add Tile form renders `.private-checkbox-label`.
- `DeletesTile_WhenRemoveButtonClicked`: clicks `.tile-delete-btn` on a tile and verifies `DELETE api/items/widgets/<id>` was sent.

- [ ] **Step 2: Write `HealthMonitorWidgetTests.cs` inheriting `BunitContext`**

- `RendersHealthyBannerAndMetrics_WhenBackendOnline`: verifies `.health-status-banner.healthy`, `"Healthy"`, `"Dashboard.Api"`, `"InMemoryFallback"`, and `"42s"` uptime render.
- `RendersDegradedBanner_WhenBackendOffline`: handler throws `HttpRequestException("Connection refused")`; verifies `.health-status-banner.degraded`, `"Unreachable"`, and `"Offline"` storage mode render.
- `RefreshButton_ReprobesHealthEndpoint`: clicks Refresh button and verifies 2 total `GET api/health` requests were made.
- `Dispose_CancelsPeriodicTimerCleanly`: renders component and calls `Dispose()` on `BunitContext` verifying no exception is thrown.

- [ ] **Step 3: Write `BambuPrintMonitorWidgetTests.cs` inheriting `BunitContext`**

- `RendersActivePrintJobTempsAmsSlotsAndRecentJobs`: verifies printer name, job name, progress percentage, layer count, nozzle/bed temps, AMS slot labels (`A1`–`A4`), and recent jobs list render from stub feed.
- `SimulateMqttPush_PostsStatusAndReloadsFeed`: clicks `"Simulate MQTT Push"` button, verifies `POST api/print-status` is called followed by a reload `GET api/print-status`, and UI reflects updated progress (`90%`).

- [ ] **Step 4: Build with `-warnaserror` and run all tests**

Run: `dotnet build MiniAppHub.slnx --configuration Release -warnaserror; dotnet test MiniAppHub.slnx --configuration Release --no-build --verbosity normal`
Expected: `0 Warning(s)`, `0 Error(s)`, all xUnit and bUnit tests pass.

- [ ] **Step 5: Commit**

```powershell
git add tests/Dashboard.Tests/Client/Widgets
git commit -m "test(client): add bUnit component tests for core dashboard widgets"
```

---

### Task 6: Wire `dotnet test` into CI Workflow and Run Full Gated Verification

**Files:**
- Modify: `.github/workflows/ci-build.yml`

**Interfaces:**
- Consumes: `MiniAppHub.slnx` containing `tests/Dashboard.Tests/Dashboard.Tests.csproj`.
- Produces: Updated `.github/workflows/ci-build.yml` that runs `dotnet test` between Release build and Blazor WASM publish.

- [ ] **Step 1: Add `Run unit and component tests` step to `.github/workflows/ci-build.yml`**

Insert immediately after `Build solution (Release)` and before `Verify Blazor WASM publish (Netlify target)`:
```yaml
      - name: Run unit and component tests
        run: dotnet test MiniAppHub.slnx --configuration Release --no-build --verbosity normal
```
Keep all existing steps and `-warnaserror` unchanged.

- [ ] **Step 2: Run full pre-push gated CI verification**

Run:
```powershell
dotnet restore MiniAppHub.slnx
dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror
dotnet test MiniAppHub.slnx --configuration Release --no-build --verbosity normal
dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release --no-build --output "$env:TEMP\polyapp-release-check"
```
Expected: All 4 commands exit `0`, build reports `0 Warning(s)` and `0 Error(s)`, all tests pass, and Blazor WASM publishes cleanly.

- [ ] **Step 3: Commit**

```powershell
git add .github/workflows/ci-build.yml docs/superpowers
git commit -m "ci: run dotnet test in gated build workflow"
```
