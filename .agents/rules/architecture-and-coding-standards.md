---
trigger: always_on
---

# Architecture & Coding Standards (MiniAppHub)

## 1. Project Boundaries (`MiniAppHub.slnx`)
- **Target Framework:** All projects target `net10.0` with `<Nullable>enable</Nullable>` and `<ImplicitUsings>enable</ImplicitUsings>`.
- **`src/Dashboard.Shared`:** Pure contract library (`UserItemDocument`, DTOs, `PartitionKeys`). Keep free of framework-specific dependencies (no Blazor or Azure Functions packages).
- **`src/Dashboard.Api`:** Azure Functions v4 Isolated Worker (`net10.0`). All HTTP triggers reside in `src/Dashboard.Api/Functions/` and use `IUserItemsRepository` for persistence.
- **`src/Dashboard.Client`:** Standalone Blazor WebAssembly (`net10.0`). Communicates with the backend exclusively through `DashboardApiClient` (`src/Dashboard.Client/Services/DashboardApiClient.cs`).

## 2. Persistence & Serialization Invariants
- **Single-Table Azure Table Storage Design:** All persisted entities inherit from `UserItemDocument` (`id`, `partitionKey`, `updatedAtUtc`) and use logical partition keys defined in `PartitionKeys` (`"tokens"`, `"widgets"`, `"print-history"`).
- **Repository Parity:** Every feature using `IUserItemsRepository` must work identically with both `TableStorageUserItemsRepository` (when `TableStorageConnectionString` is configured) and `InMemoryUserItemsRepository` (local/CI fallback). When adding a new feature or widget type, seed sensible default development data in `InMemoryUserItemsRepository` if appropriate.
- **JSON Serialization:** Always use `System.Text.Json` attributes (`[JsonPropertyName("...")]`) on shared DTOs. `TableStorageUserItemsRepository` stores normalized `System.Text.Json` payloads in chunked UTF-16 string properties (`Payload0..PayloadN` + `PayloadChunkCount`) using `TableUpdateMode.Replace` without any `Newtonsoft.Json` dependency.

## 3. Authentication & Authorization Invariants
- **Client Auth:** `Dashboard.Client` uses `EdgeSessionAuthStateProvider` (`GET /auth/me` from the Netlify Edge Google OAuth gate) on all non-loopback hosts, and loopback-only `DevAuthStateProvider` when enabled in `wwwroot/appsettings.json` (`GoogleAuth:UseDevAuthFallback: true`). All pages and write controls require the `"AllowedUser"` policy (`allowed-user` role).
- **API Auth Guard (`ApiAuthGuard`):** Only `GET /api/health` is anonymous. Every other endpoint (`GET`/`POST`/`PUT`/`DELETE /api/items/*`, `GET`/`POST /api/print-status`) in `Dashboard.Api` must validate requests via `ApiAuthGuard.AuthorizeAsync(req, cancellationToken)` (or constant-time `X-Webhook-Secret` validation for headless webhook/MQTT ingestion on `POST /api/print-status`).
- **Resilient UI Fetching:** `DashboardApiClient` methods must gracefully handle offline/unreachable backend states (catching `HttpRequestException` / `JsonException`) without masking `400`/`401`/`403` auth or validation responses from a live backend.
