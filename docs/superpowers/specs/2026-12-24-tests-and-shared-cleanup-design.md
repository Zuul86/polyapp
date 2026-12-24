# Shared Model Cleanup & Automated Test Suite Design

**Date:** 2026-12-24
**Branch:** `chore/tests-and-shared-cleanup`
**Scope:** Small change (Housekeeping PR ahead of PR 5: 3D Token Generator)

## Intent & Why

Before building PR 5 (the 3D Token Generator), clean up leftover unused model files in `src/Dashboard.Shared/Models/` so there is a single unambiguous set of DTO contracts, and establish an automated xUnit + bUnit test suite wired into GitHub Actions CI so regressions across shared contracts, Azure Functions endpoints, API client fallbacks, and Blazor widgets are caught automatically.

## Goals

- Remove the 6 unreferenced legacy PR #1 model files in `src/Dashboard.Shared/Models/` (`AuthConstants.cs`, `CosmosModels.cs`, `HealthModels.cs`, `PrintMonitorModels.cs`, `WidgetModels.cs`, `TokenGeneratorModels.cs`), leaving the active `CosmosDocument` + `*Dto.cs` contracts as the sole source of truth.
- Add `tests/Dashboard.Tests/Dashboard.Tests.csproj` (`net10.0`, xUnit + bUnit 2.x) to `MiniAppHub.slnx`.
- Cover:
  - `Dashboard.Shared`: `System.Text.Json` round-trip serialization and `PartitionKeys` invariants.
  - `Dashboard.Api`: `InMemoryUserItemsRepository` (seeding, CRUD, sorting, normalization), `ApiAuthGuard` (local bypass, Bearer token, `X-Api-Key`, denial), `HealthFunction`, `UserItemsFunctions`, and `PrintMonitorFunctions` (including `X-Webhook-Secret`).
  - `Dashboard.Client`: `DashboardApiClient` (happy paths + offline/error fallbacks) and bUnit component tests for `QuickLauncherWidget`, `HealthMonitorWidget`, and `BambuPrintMonitorWidget`.
- Run `dotnet test MiniAppHub.slnx --configuration Release --no-build` in `.github/workflows/ci-build.yml`.

## Non-Goals

- Changing any existing API routes, JSON property names, or UI behavior.
- Adding Playwright / headless browser end-to-end tests or live Cosmos DB / Azurite integration tests.
- Building any part of PR 5 (3D Token Generator); that follows in its own branch and PR.

## Constraints

- Target framework `net10.0` with `<Nullable>enable</Nullable>` and `<ImplicitUsings>enable</ImplicitUsings>`.
- Zero compiler warnings and zero errors under `dotnet build MiniAppHub.slnx --configuration Release -warnaserror`.
- Do not weaken `.github/workflows/ci-build.yml`; only strengthen it by adding `dotnet test`.
- Standalone Blazor WASM publish (`dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release`) must continue to succeed cleanly.

## Approaches Considered

1. **Single unified test project (`tests/Dashboard.Tests`) + delete unused models (Chosen):**
   - Deletes the 6 zero-reference files directly rather than attempting to merge them into active DTOs (which would break existing API/client JSON shapes for no benefit).
   - Uses one `net10.0` xUnit + bUnit test project referencing `Dashboard.Shared`, `Dashboard.Api`, and `Dashboard.Client`, keeping solution structure and CI fast while the codebase is small.
2. **Three separate test projects (`Dashboard.Shared.Tests`, `Dashboard.Api.Tests`, `Dashboard.Client.Tests`):**
   - Cleaner dependency isolation if `Dashboard.Api` and `Dashboard.Client` ever conflict at MSBuild level, but adds boilerplate for a small repo. (Fallback option if `Dashboard.Api` + `Dashboard.Client` project references ever collide under `-warnaserror`.)
3. **Plain xUnit without bUnit:**
   - Skips Blazor component tests; rejected because the user explicitly opted to include bUnit so widgets and future mini-apps (like `TokenGenerator.razor`) have UI test coverage.

## Decided vs. Left to Builder

- **Decided:** Delete the 6 legacy model files; use xUnit + bUnit 2.x; wire `dotnet test` into `ci-build.yml`; cover Shared, API, `DashboardApiClient`, and all 3 dashboard widgets.
- **Left to builder:** Exact test helper structure (`StubHttpMessageHandler`, `DefaultHttpContext` helpers) and splitting into separate test projects only if a hard SDK/MSBuild conflict prevents referencing `Dashboard.Api` and `Dashboard.Client` from one `.csproj`.
