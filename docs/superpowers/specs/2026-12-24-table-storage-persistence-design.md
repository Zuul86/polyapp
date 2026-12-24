# Azure Table Storage Persistence Design

**Date:** 2026-12-24
**Branch:** `feat/table-storage-persistence`
**Scope:** Small change (Replace Cosmos DB with Azure Table Storage in `Dashboard.Api`)

## Intent & Why

Replace Azure Cosmos DB with **Azure Table Storage** as the cloud persistence backend for `Dashboard.Api` so MiniAppHub can reuse the storage account already required by Azure Functions and keep cloud hosting costs near zero (~pennies/month), while retaining full cross-device sync and remote Bambu Lab A1 webhook ingestion.

## Goals

- Replace `Microsoft.Azure.Cosmos` (and direct `Newtonsoft.Json` dependency) in `src/Dashboard.Api/Dashboard.Api.csproj` with `Azure.Data.Tables`.
- Implement `TableStorageUserItemsRepository` (`IUserItemsRepository`) targeting an Azure Table Storage table named `UserItems` (configurable via `TableStorageTableName`, defaulting to `"UserItems"`), using `PartitionKey = partitionKey` and `RowKey = id`.
- Select persistence in `src/Dashboard.Api/Program.cs` via a dedicated `TableStorageConnectionString` environment variable:
  - When set (e.g., `UseDevelopmentStorage=true` for Azurite Table Storage on port `10002`, or an Azure Storage connection string in production), register `TableStorageUserItemsRepository` (`StorageMode = "TableStorage"`).
  - When blank/unset, fall back to pre-seeded `InMemoryUserItemsRepository` (`StorageMode = "InMemoryFallback"`).
- Store normalized JSON payloads in `TableEntity` rows using **Approach A (chunked string payload)**:
  - `PayloadChunkCount` (`int`) + `Payload0`, `Payload1`, … (`string`, 32,000 UTF-16 characters per chunk) so normal items (`widgets`, `print-history`, simple `tokens`) stay human-readable in a single `Payload0` column while larger `TokenPresetDto` documents with inline SVG/heightmap `assetDataUri` values automatically span multiple chunks without hitting Table Storage's 64 KB per-property limit.
  - Ensure `CreateIfNotExistsAsync` runs lazily (once per repository lifetime, thread-safe) before table operations so deployments require no manual table provisioning.
  - Return items from `ListByPartitionAsync` sorted identically to `InMemoryUserItemsRepository` (`sortOrder` ascending, then `updatedAtUtc` descending) for strict repository parity.
- Remove `CosmosUserItemsRepository.cs` and rename `CosmosDocument` → `UserItemDocument` in `src/Dashboard.Shared/Models/UserItemDocument.cs` (preserving identical JSON property names: `id`, `partitionKey`, `ownerEmail`, `updatedAtUtc`).
- Update `local.settings.sample.json`, unit tests (`TableStorageUserItemsRepositoryTests` covering chunking/reassembly, CRUD, sorting, and edge cases using a stubbed/mocked `TableClient`), documentation (`docs/*.md`, `spec.md`), and workspace agent rules/skills (`.agents/`).

## Non-Goals

- Moving persistence to browser storage (`localStorage` / `IndexedDB`).
- Offloading `assetDataUri` attachments to Azure Blob Storage (can be added later only if presets ever exceed Table Storage's ~448 KB UTF-16 chunk ceiling).
- Changing any HTTP routes, DTO JSON wire formats, authentication rules (`ApiAuthGuard`, `X-Webhook-Secret`), or Blazor client UI behavior.
- Requiring a live Azure subscription or live Azurite daemon during `dotnet test` in CI.

## Anti-Goals

- Breaking repository parity between `TableStorageUserItemsRepository` and `InMemoryUserItemsRepository` (ID generation, partition normalization, `updatedAtUtc` stamping, or sort ordering).
- Leaving stale Cosmos DB NuGet packages or misleading Cosmos-only instructions behind.

## Constraints

- Target framework `net10.0` with `<Nullable>enable</Nullable>` and `<ImplicitUsings>enable</ImplicitUsings>`.
- Zero compiler warnings and zero errors under `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`, all `dotnet test` tests passing, and clean Blazor WASM publish.
- Azure Table Storage entity constraints: max 64 KB UTF-16 (32,768 chars) per string property; max 1 MB total entity size; `RowKey` cannot contain `/`, `\`, `#`, or `?` (validate or reject cleanly if supplied).
- Note on `UpsertAsync` cleanup: use `TableUpdateMode.Replace` so shrinking a previously multi-chunk payload removes stale `PayloadN` columns from earlier writes.

## Approaches Considered

1. **Approach A — Chunked JSON Payload in `TableEntity` (Chosen):**
   - Stores `PayloadChunkCount` + `Payload0..PayloadN` (32,000-char UTF-16 chunks) with `TableUpdateMode.Replace`.
   - *Trade-offs:* ~25 lines of chunk/reassembly code, easily unit-tested; keeps `IUserItemsRepository` completely generic, preserves nested DTO JSON (`FilamentSlots`, `FrontFace`/`BackFace`), remains human-readable in Storage Explorer, and supports inline token artwork up to ~448 KB (14 chunks) within Table Storage's 1 MB entity limit.
2. **Approach B — Single `PayloadJson` Property (Rejected):**
   - Stores the entire JSON string in one property.
   - *Trade-offs:* Slightly simpler code, but fails with HTTP 400 whenever a saved `TokenPresetDto` with inline `assetDataUri` exceeds ~32k characters.
3. **Typed Per-DTO Table Columns (Rejected):**
   - Maps individual DTO properties to Table columns.
   - *Trade-offs:* Breaks the generic `IUserItemsRepository` abstraction and still requires JSON serialization for nested arrays/objects (`FilamentSlots`, `TokenFaceReliefDto`, `SplitBodyOptionsDto`).

## Decided vs. Left to Builder

- **Decided:** Dedicated `TableStorageConnectionString` with `InMemoryUserItemsRepository` fallback; Approach A chunked JSON payload (`Payload0..N` + `PayloadChunkCount`, 32,000 chars/chunk); remove Cosmos DB completely; rename `CosmosDocument` → `UserItemDocument`; maintain `sortOrder` asc + `updatedAtUtc` desc parity.
- **Left to builder:** Exact chunk cap validation (e.g., max 14 chunks / ~448 KB with clear error message), `TableClient` lazy initialization synchronization primitive (`SemaphoreSlim` / `Lazy<Task>`), and exact fake/mock structure for `TableStorageUserItemsRepositoryTests`.
