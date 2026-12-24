# Azure Table Storage Persistence Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace Azure Cosmos DB with Azure Table Storage (`Azure.Data.Tables`) in `Dashboard.Api` using chunked JSON `TableEntity` storage, dedicated `TableStorageConnectionString` configuration with `InMemoryUserItemsRepository` fallback, clean `UserItemDocument` naming, unit tests, and updated docs/rules.

**Architecture:** `TableStorageUserItemsRepository` implements `IUserItemsRepository` against a single `UserItems` table (`PartitionKey = partitionKey`, `RowKey = id`) using `Azure.Data.Tables.TableClient`. Each normalized JSON payload is split into 32,000-char UTF-16 string chunks (`Payload0`..`PayloadN` + `PayloadChunkCount`) and written with `TableUpdateMode.Replace` so shrinking payloads clean up obsolete chunk properties; `Program.cs` selects `TableStorageUserItemsRepository` when `TableStorageConnectionString` is non-empty and falls back to `InMemoryUserItemsRepository` otherwise.

**Tech Stack:** .NET 10.0 (`net10.0`, nullable enabled, implicit usings), Azure Functions v4 Isolated Worker, `Azure.Data.Tables`, `System.Text.Json`, xUnit, bUnit.

**Spec:** [docs/superpowers/specs/2026-12-24-table-storage-persistence-design.md](../specs/2026-12-24-table-storage-persistence-design.md)

## Global Constraints

- Target framework `net10.0` with `<Nullable>enable</Nullable>` and `<ImplicitUsings>enable</ImplicitUsings>`.
- Zero warnings and zero errors under `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`.
- All existing and new tests pass under `dotnet test MiniAppHub.slnx --configuration Release --no-build`.
- Standalone Blazor WASM publish (`dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release --no-build`) succeeds cleanly.
- JSON wire format for all shared DTOs (`id`, `partitionKey`, `ownerEmail`, `updatedAtUtc`, and DTO properties) and all HTTP routes remain unchanged.
- Do not require a live Azure subscription or live Azurite daemon during `dotnet test`.

## Review Focus

1. **Shrinking a multi-chunk payload on update:** Updating an item from 3 chunks down to 1 chunk uses `TableUpdateMode.Replace` so stale `Payload1`/`Payload2` columns are removed and subsequent reads return only the new payload. (Pinned in Task 2)
2. **Oversized payload exceeding the 1 MB entity ceiling (> 448,000 UTF-16 chars / 14 chunks):** `UpsertAsync` throws `ArgumentException` with a clear message before hitting Table Storage, and `UserItemsFunctions.UpsertAsync` returns `400 Bad Request`. (Pinned in Task 2)
3. **Forbidden Table Storage `RowKey` characters (`/`, `\`, `#`, `?`, or control chars):** `ValidateRowKey` throws `ArgumentException` on `GetByIdAsync`, `UpsertAsync`, and `DeleteAsync`, and `UserItemsFunctions` returns `400 Bad Request`. (Pinned in Task 2)
4. **Cold-start concurrency & retry on `CreateIfNotExistsAsync`:** Concurrent initial calls execute `CreateIfNotExistsAsync` only once, and if an initial call fails, the next call retries rather than caching a faulted task. (Pinned in Task 2)
5. **Corrupt or missing chunk in an existing entity:** Reading an entity whose `PayloadChunkCount` expects a missing `PayloadN` property throws `InvalidDataException` instead of returning truncated JSON. (Pinned in Task 2)

---

### Task 1: Rename `CosmosDocument` to `UserItemDocument` in `Dashboard.Shared`

**Files:**
- Create: `src/Dashboard.Shared/Models/UserItemDocument.cs`
- Delete: `src/Dashboard.Shared/Models/CosmosDocument.cs`
- Modify: `src/Dashboard.Shared/Models/WidgetConfigDto.cs:5-11`
- Modify: `src/Dashboard.Shared/Models/TokenPresetDto.cs:91-97`
- Modify: `src/Dashboard.Shared/Models/PrintStatusDto.cs:23-29`
- Test: `tests/Dashboard.Tests/Shared/SharedModelsTests.cs`

**Interfaces:**
- Consumes: Existing `PartitionKeys` constants (`"tokens"`, `"widgets"`, `"print-history"`).
- Produces: `public abstract record UserItemDocument` in `Dashboard.Shared.Models` (`Id`, `PartitionKey`, `OwnerEmail`, `UpdatedAtUtc`) and `public static class PartitionKeys` in `src/Dashboard.Shared/Models/UserItemDocument.cs`.

- [ ] **Step 1: Write the failing test**

Add a test to `tests/Dashboard.Tests/Shared/SharedModelsTests.cs` verifying the renamed base contract:

```csharp
[Fact]
public void PersistedDtos_InheritFromUserItemDocument_WithExpectedBaseProperties()
{
    UserItemDocument widget = new WidgetConfigDto { Title = "Tile", Url = "https://example.com" };
    UserItemDocument token = new TokenPresetDto { Name = "Coin" };
    UserItemDocument print = new PrintStatusDto();

    Assert.Equal(PartitionKeys.Widgets, widget.PartitionKey);
    Assert.Equal(PartitionKeys.Tokens, token.PartitionKey);
    Assert.Equal(PartitionKeys.PrintHistory, print.PartitionKey);
    Assert.False(string.IsNullOrWhiteSpace(widget.Id));
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter "FullyQualifiedName~SharedModelsTests"`
Expected: FAIL to compile because `UserItemDocument` does not exist yet.

- [ ] **Step 3: Create `UserItemDocument.cs`, remove `CosmosDocument.cs`, and update DTO base types**

Create `src/Dashboard.Shared/Models/UserItemDocument.cs` with `PartitionKeys` and `public abstract record UserItemDocument` (same `[JsonPropertyName]` attributes and defaults as `CosmosDocument`, with Table Storage XML doc comments). Delete `src/Dashboard.Shared/Models/CosmosDocument.cs`. Update `WidgetConfigDto`, `TokenPresetDto`, and `PrintStatusDto` to inherit from `UserItemDocument`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter "FullyQualifiedName~SharedModelsTests"`
Expected: PASS (all tests in `SharedModelsTests` pass).

- [ ] **Step 5: Commit**

```bash
git add src/Dashboard.Shared/Models tests/Dashboard.Tests/Shared/SharedModelsTests.cs
git commit -m "refactor(shared): rename CosmosDocument to UserItemDocument"
```

---

### Task 2: Replace Cosmos DB with `TableStorageUserItemsRepository` in `Dashboard.Api`

**Files:**
- Modify: `src/Dashboard.Api/Dashboard.Api.csproj:11-21`
- Create: `src/Dashboard.Api/Services/UserItemStorageHelper.cs`
- Create: `src/Dashboard.Api/Services/TableStorageUserItemsRepository.cs`
- Delete: `src/Dashboard.Api/Services/CosmosUserItemsRepository.cs`
- Modify: `src/Dashboard.Api/Services/IUserItemsRepository.cs:5-10`
- Modify: `src/Dashboard.Api/Services/InMemoryUserItemsRepository.cs:8-96,150-161`
- Modify: `src/Dashboard.Api/Functions/UserItemsFunctions.cs:43-128`
- Modify: `src/Dashboard.Api/Program.cs:1-40`
- Modify: `src/Dashboard.Api/local.settings.sample.json:1-16`
- Modify: `src/Dashboard.Api/local.settings.json:1-16` (local gitignored file; update in place, do not commit)
- Create: `tests/Dashboard.Tests/Api/TableStorageUserItemsRepositoryTests.cs`
- Modify: `tests/Dashboard.Tests/Api/FunctionsTests.cs`
- Modify: `tests/Dashboard.Tests/Api/InMemoryUserItemsRepositoryTests.cs`

**Interfaces:**
- Consumes: `IUserItemsRepository`, `PartitionKeys`, `UserItemDocument` (Task 1), `Azure.Data.Tables.TableClient`.
- Produces:
  - `internal static class UserItemStorageHelper` with:
    - `string NormalizeDocumentJson(string partitionKey, JsonElement item, out string id)`
    - `IReadOnlyList<JsonElement> OrderItems(IEnumerable<JsonElement> items)`
    - `void ValidateRowKey(string id)`
  - `public sealed class TableStorageUserItemsRepository(TableClient tableClient) : IUserItemsRepository` with:
    - `public const string DefaultTableName = "UserItems";`
    - `public const int MaxChunkChars = 32_000;`
    - `public const int MaxChunkCount = 14;`
    - `public string StorageMode => "TableStorage";`
  - Environment configuration in `Program.cs`:
    - `TableStorageConnectionString` (empty/unset → `InMemoryUserItemsRepository`)
    - `TableStorageTableName` (optional; defaults to `TableStorageUserItemsRepository.DefaultTableName`)

- [ ] **Step 1: Swap NuGet packages in `src/Dashboard.Api/Dashboard.Api.csproj`**

Remove `Microsoft.Azure.Cosmos` and `Newtonsoft.Json` package references and add `Azure.Data.Tables` (version `12.11.0`, or latest stable `12.x` that restores cleanly on `net10.0`). Run `dotnet restore MiniAppHub.slnx` to confirm packages resolve cleanly.

- [ ] **Step 2: Write the failing unit tests for `TableStorageUserItemsRepository` and `UserItemsFunctions` invalid-input handling**

Create `tests/Dashboard.Tests/Api/TableStorageUserItemsRepositoryTests.cs` with an internal `FakeTableClient : TableClient` (using `TableClient`'s protected parameterless constructor, `AsyncPageable<TableEntity>.FromPages(...)`, and an in-memory dictionary keyed by `(PartitionKey, RowKey)` that enforces `TableUpdateMode.Replace` vs `Merge` and records `CreateIfNotExistsCalls` and optional failure injection). Include tests covering:
- `StorageMode_ReturnsTableStorage`
- `UpsertGetDelete_SmallPayload_StoresSinglePayload0ChunkAndRoundTrips` (verifies `PayloadChunkCount == 1`, `Payload0` present, `GetByIdAsync` returns document, `DeleteAsync` returns `true` then `false` on 404).
- `UpsertAndGet_LargePayload_ChunksAcross32kCharPropertiesAndReassemblesExactJson` (payload of ~75,000 chars → `PayloadChunkCount == 3`, each chunk `<= 32_000`, round-tripped `JsonElement` matches exact string).
- `Upsert_ShrinkingMultiChunkPayload_UsesReplaceModeAndRemovesStaleChunks` (pins Review Focus #1: upsert 75,000-char payload, then upsert 100-char payload with same ID; stored entity has `PayloadChunkCount == 1`, `Payload1`/`Payload2` absent, `GetByIdAsync` returns new payload).
- `Upsert_PayloadExceedingMaxChunkCapacity_ThrowsArgumentExceptionBeforeTableCall` (pins Review Focus #2: payload > `MaxChunkChars * MaxChunkCount` = 448,000 chars throws `ArgumentException`, zero upsert calls made).
- `InvalidRowKeyCharacters_ThrowsArgumentException` (`[Theory]` with `"bad/id"`, `"bad\\id"`, `"bad#id"`, `"bad?id"`, `"bad\nid"` across `UpsertAsync`, `GetByIdAsync`, `DeleteAsync` — pins Review Focus #3).
- `ConcurrentInitialCalls_InvokeCreateIfNotExistsOnce_AndRetryAfterFailure` (pins Review Focus #4: first call fails, second succeeds, parallel third/fourth calls do not invoke `CreateIfNotExistsAsync` again).
- `GetByIdAsync_MissingChunkProperty_ThrowsInvalidDataException` (pins Review Focus #5: entity with `PayloadChunkCount = 2` and only `Payload0` throws `InvalidDataException`).
- `ListByPartitionAsync_OrdersBySortOrderThenUpdatedAtDesc` (pins sorting parity with `InMemoryUserItemsRepository`).

Also add a test in `tests/Dashboard.Tests/Api/FunctionsTests.cs`:
- `UserItemsFunctions_UpsertAndGet_ReturnBadRequest_ForInvalidRowKeyCharacter` (e.g., `id = "bad#key"` returns `BadRequestObjectResult`).

- [ ] **Step 3: Run tests to verify they fail**

Run: `dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter "FullyQualifiedName~TableStorageUserItemsRepositoryTests"`
Expected: FAIL to compile because `TableStorageUserItemsRepository` does not exist yet.

- [ ] **Step 4: Implement `UserItemStorageHelper`, `TableStorageUserItemsRepository`, and wire up `Program.cs` / `UserItemsFunctions.cs`**

1. Create `src/Dashboard.Api/Services/UserItemStorageHelper.cs`:
   - Move `NormalizeDocumentJson(string partitionKey, JsonElement item, out string id)` from `InMemoryUserItemsRepository`.
   - Add `OrderItems(IEnumerable<JsonElement> items)` matching `sortOrder` asc (`int.MaxValue` default), then `updatedAtUtc` desc.
   - Add `ValidateRowKey(string id)` rejecting null/whitespace, `/`, `\`, `#`, `?`, or control chars (`c <= '\u001F'` or `c is >= '\u007F' and <= '\u009F'`) with `ArgumentException`.
2. Create `src/Dashboard.Api/Services/TableStorageUserItemsRepository.cs`:
   - Uses `SemaphoreSlim` + `volatile bool _tableInitialized` inside `EnsureTableInitializedAsync(CancellationToken)` so `CreateIfNotExistsAsync` runs once and retries if a prior call failed.
   - `UpsertAsync`: normalizes JSON via `UserItemStorageHelper.NormalizeDocumentJson`, validates `id` via `ValidateRowKey`, splits JSON into `MaxChunkChars` (`32_000`) chunks (throwing `ArgumentException` if chunk count > `MaxChunkCount` = `14`), builds `TableEntity(normalizedPk, id)` with `PayloadChunkCount`, `Payload0..N`, `UpdatedAtUtc`, and calls `UpsertEntityAsync(entity, TableUpdateMode.Replace, cancellationToken)`.
   - `GetByIdAsync`: validates `id`, reads via `GetEntityAsync<TableEntity>` catching `RequestFailedException` (`Status == 404` → `null`), reassembles chunks strictly checking `0..chunkCount-1` (throwing `InvalidDataException` if corrupt/missing).
   - `ListByPartitionAsync`: queries with `TableClient.CreateQueryFilter($"PartitionKey eq {normalizedPk}")`, reassembles each entity, returns `UserItemStorageHelper.OrderItems(results)`.
   - `DeleteAsync`: validates `id`, calls `DeleteEntityAsync(normalizedPk, id, ETag.All, cancellationToken)` catching `RequestFailedException` (`Status == 404` → `false`).
3. Delete `src/Dashboard.Api/Services/CosmosUserItemsRepository.cs`.
4. Update `src/Dashboard.Api/Services/InMemoryUserItemsRepository.cs` to use `UserItemStorageHelper.NormalizeDocumentJson`, `UserItemStorageHelper.ValidateRowKey`, and `UserItemStorageHelper.OrderItems`, update XML doc comment, and update the seeded `widget-cosmos-explorer` tile to `"widget-storage-explorer"` (`"Azure Storage Explorer"`, `"Inspect UserItems table partitions (tokens, widgets, print-history) in Azure Storage Explorer."`, `"https://portal.azure.com"`).
5. Update `src/Dashboard.Api/Services/IUserItemsRepository.cs` XML doc comment.
6. Update `src/Dashboard.Api/Functions/UserItemsFunctions.cs` (`GetByIdAsync`, `UpsertAsync`, `DeleteAsync`) to catch `ArgumentException` and return `BadRequestObjectResult(new { error = ex.Message })`.
7. Update `src/Dashboard.Api/Program.cs` to replace `CosmosDbConnectionString` / `CosmosClient` with `TableStorageConnectionString` + optional `TableStorageTableName` (default `TableStorageUserItemsRepository.DefaultTableName`), registering `TableClient` and `TableStorageUserItemsRepository` when set, otherwise `InMemoryUserItemsRepository`.
8. Update `src/Dashboard.Api/local.settings.sample.json` and local `src/Dashboard.Api/local.settings.json` (`"TableStorageConnectionString": ""` and `"TableStorageTableName": "UserItems"` in place of `"CosmosDbConnectionString"`).

- [ ] **Step 5: Run full test suite to verify all tests pass**

Run: `dotnet test MiniAppHub.slnx`
Expected: PASS (all Shared, Api, and Client tests pass with 0 failures).

- [ ] **Step 6: Commit**

```bash
git add src/Dashboard.Api tests/Dashboard.Tests/Api
git commit -m "feat(api): replace Cosmos DB with chunked Azure Table Storage repository"
```

---

### Task 3: Update Documentation, Workspace Rules/Skills, and Run Gated CI Checks

**Files:**
- Modify: `docs/architecture.md`
- Modify: `docs/api-and-data-model.md`
- Modify: `docs/adding-mini-apps-and-widgets.md`
- Modify: `docs/README.md`
- Modify: `docs/setup-windows.md`
- Modify: `docs/setup-linux.md`
- Modify: `spec.md`
- Modify: `src/Dashboard.Client/wwwroot/js/tokenGeometryBuilder.js:708-715`
- Modify: `.agents/rules/AGENTS.md`
- Modify: `.agents/rules/architecture-and-coding-standards.md`
- Modify: `.agents/skills/scaffold-widget-or-miniapp/SKILL.md`

**Interfaces:**
- Consumes: Final class names (`UserItemDocument`, `TableStorageUserItemsRepository`), env var names (`TableStorageConnectionString`, `TableStorageTableName`), and `StorageMode` (`"TableStorage"` / `"InMemoryFallback"`) from Tasks 1–2.
- Produces: Accurate documentation and agent guidance with zero stale Cosmos DB references outside historical `docs/superpowers/` records.

- [ ] **Step 1: Update documentation, comment, and `.agents/` rules/skills**

Update all listed files to describe **Azure Table Storage** (`UserItems` table, `PartitionKey` + `RowKey`, chunked `Payload0..N` JSON storage, `TableStorageConnectionString` / `TableStorageTableName`, Azurite Table emulator on port `10002`, `UserItemDocument`, and `TableStorageUserItemsRepository` / `InMemoryUserItemsRepository` parity). Also update the inline comment in `src/Dashboard.Client/wwwroot/js/tokenGeometryBuilder.js` referencing the storage document size limit.

- [ ] **Step 2: Verify no stale Cosmos DB references remain outside historical specs/plans**

Run (PowerShell):
`Get-ChildItem -Path src,tests,docs,.agents,spec.md -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.FullName -notmatch 'superpowers' } | Select-String -Pattern "Cosmos"`
Expected: No matches.

- [ ] **Step 3: Run full gated CI validation sequence**

Run:
1. `dotnet restore MiniAppHub.slnx`
2. `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`
3. `dotnet test MiniAppHub.slnx --configuration Release --no-build`
4. `dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release --no-build --output $env:TEMP\polyapp-release-check`

Expected: `0 Warning(s)`, `0 Error(s)`, 100% tests passing, clean Blazor WASM publish.

- [ ] **Step 4: Commit**

```bash
git add docs spec.md .agents src/Dashboard.Client/wwwroot/js/tokenGeometryBuilder.js
git commit -m "docs: update architecture, setup docs, and agent rules for Table Storage"
```
