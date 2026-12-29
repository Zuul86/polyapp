# API Reference & Azure Table Storage Data Model

## 1. Azure Table Storage Schema

MiniAppHub uses a single-table design in **Azure Table Storage** (`Azure.Data.Tables`) so the backend can reuse the Storage Account already required by Azure Functions with near-zero cloud cost.

- **Table Name:** `UserItems` (configurable via `TableStorageTableName`)
- **Partition Key (`PartitionKey`):** `"tokens" | "widgets" | "print-history"`
- **Row Key (`RowKey`):** Document `id` (max `512` chars; validated against Table Storage forbidden characters `/`, `\`, `#`, `?`, and control characters)
- **Chunked JSON Payload:** Each entity stores `PayloadChunkCount` (`int`), `UpdatedAtUtc` (`string`), and normalized UTF-16 JSON chunks in `Payload0`, `Payload1`, … (up to `32,000` characters per property, max `14` chunks / `448,000` chars) written with `TableUpdateMode.Replace` so shrinking payloads clean up obsolete chunk properties. Normal items fit in a single human-readable `Payload0` property while larger token presets with inline SVG/heightmap data URIs stay safely below Table Storage's 64 KB per-property and 1 MB entity limits.

### Base Document Contract (`UserItemDocument`)
Defined in [UserItemDocument.cs](../src/Dashboard.Shared/Models/UserItemDocument.cs):
```json
{
  "id": "string",
  "partitionKey": "tokens | widgets | print-history",
  "updatedAtUtc": "2026-11-07T16:00:00Z"
}
```

### Logical Partitions (`PartitionKeys`)

| Partition Key (`partitionKey`) | Constant | DTO Model | Purpose |
| :--- | :--- | :--- | :--- |
| `"widgets"` | `PartitionKeys.Widgets` | [WidgetConfigDto](../src/Dashboard.Shared/Models/WidgetConfigDto.cs) | Quick Launcher tiles (`title`, `description`, `icon`, `targetUrl`, `category`, `isPrivateOnly`, `order`, `openInNewTab`). |
| `"print-history"` | `PartitionKeys.PrintHistory` | [PrintStatusDto](../src/Dashboard.Shared/Models/PrintStatusDto.cs) | Active Bambu Lab A1 status (`id = "print-latest"`) and historical print log records (`printerName`, `state`, `jobName`, `progressPercent`, `currentLayer`, `totalLayers`, `remainingMinutes`, `nozzleTempCelsius`, `bedTempCelsius`, `filamentSlots`). |
| `"tokens"` | `PartitionKeys.Tokens` | [TokenPresetDto](../src/Dashboard.Shared/Models/TokenPresetDto.cs) | Saved 3D Token Generator parameter presets (`diameterMm`, `thicknessMm`, `rimWidthMm`, `topRimText`, `bottomRimText`, `frontFace`, `backFace`, `splitBody`). |

---

## 2. Repository Pattern & Serialization (`IUserItemsRepository`)

Defined in [IUserItemsRepository.cs](../src/Dashboard.Api/Services/IUserItemsRepository.cs) and registered in [Program.cs](../src/Dashboard.Api/Program.cs):

1. **`TableStorageUserItemsRepository`** ([TableStorageUserItemsRepository.cs](../src/Dashboard.Api/Services/TableStorageUserItemsRepository.cs)):
   - Activated automatically when `TableStorageConnectionString` is set in configuration (`local.settings.json` or Azure Function App settings; set to `UseDevelopmentStorage=true` to test against Azurite Table Storage on port `10002`).
   - Lazily calls `CreateIfNotExistsAsync` once on first use, chunks/reassembles normalized `System.Text.Json` payloads across `Payload0..PayloadN` using `TableUpdateMode.Replace`, and orders results by `sortOrder` ascending then `updatedAtUtc` descending for parity with `InMemoryUserItemsRepository`.
2. **`InMemoryUserItemsRepository`** ([InMemoryUserItemsRepository.cs](../src/Dashboard.Api/Services/InMemoryUserItemsRepository.cs)):
   - Activated automatically when `TableStorageConnectionString` is empty or omitted.
   - Pre-seeded in `SeedDefaults()` with starter Quick Launcher tiles, a default 3D token preset (`preset-default-commemorative`), an active Bambu Lab A1 print state (`print-latest`), and recent print history (`job-history-01`, `job-history-02`).

---

## 3. Azure Functions HTTP Endpoints (`src/Dashboard.Api`)

### `GET /api/health`
- **Function:** [HealthFunction.cs](../src/Dashboard.Api/Functions/HealthFunction.cs)
- **Auth:** Anonymous
- **Response (`200 OK` — [HealthStatusDto](../src/Dashboard.Shared/Models/HealthStatusDto.cs)):**
  ```json
  {
    "status": "Healthy",
    "service": "Dashboard.Api",
    "framework": ".NET 10.0.x",
    "storageMode": "InMemoryFallback",
    "timestampUtc": "2026-11-07T16:00:00Z",
    "uptimeSeconds": 42
  }
  ```

### `GET /api/items/{partitionKey}`
- **Function:** `GetItemsByPartition` in [UserItemsFunctions.cs](../src/Dashboard.Api/Functions/UserItemsFunctions.cs)
- **Route Parameters:** `partitionKey` (`tokens`, `widgets`, or `print-history`)
- **Auth:** Requires `ApiAuthGuard` (`X-Edge-Auth` HS256 JWT, RS256 Google ID token `Authorization: Bearer`, or `X-Api-Key`; returns `401` or `403` when unauthorized). Zero-config local bypass only when all `GoogleAuth__*` vars are empty and `GoogleAuth__RequireAuth` is not `"true"`.
- **Response (`200 OK`):** JSON array of documents in that partition ordered by `sortOrder ASC`, then `updatedAtUtc DESC`. Returns `400 Bad Request` if `partitionKey` is not in `PartitionKeys.All`.

### `GET /api/items/{partitionKey}/{id}`
- **Function:** `GetItemById` in [UserItemsFunctions.cs](../src/Dashboard.Api/Functions/UserItemsFunctions.cs)
- **Auth:** Requires `ApiAuthGuard` (`401`/`403` on failure).
- **Response:** `200 OK` with the JSON document, or `404 Not Found`.

### `POST` / `PUT /api/items/{partitionKey}`
- **Function:** `UpsertItem` in [UserItemsFunctions.cs](../src/Dashboard.Api/Functions/UserItemsFunctions.cs)
- **Auth:** Requires `ApiAuthGuard` (`401`/`403` on failure).
- **Behavior:** Ensures `id` (auto-generated GUID if missing), sets `partitionKey` from the route, stamps `updatedAtUtc`, and upserts into `IUserItemsRepository`.
- **Response:** `200 OK` with the persisted JSON document.

### `DELETE /api/items/{partitionKey}/{id}`
- **Function:** `DeleteItem` in [UserItemsFunctions.cs](../src/Dashboard.Api/Functions/UserItemsFunctions.cs)
- **Auth:** Requires `ApiAuthGuard` (`401`/`403` on failure).
- **Response:** `204 No Content` if deleted, or `404 Not Found`.

### `GET /api/print-status`
- **Function:** `GetPrintStatus` in [PrintMonitorFunctions.cs](../src/Dashboard.Api/Functions/PrintMonitorFunctions.cs)
- **Auth:** Requires `ApiAuthGuard` (`401`/`403` on failure).
- **Response (`200 OK` — `PrintMonitorFeedDto` in [PrintStatusDto.cs](../src/Dashboard.Shared/Models/PrintStatusDto.cs)):**
  - `current`: The latest active print status (`id = "print-latest"`).
  - `recentJobs`: Up to 8 historical print job snapshots from `"print-history"`.

### `POST /api/print-status`
- **Function:** `IngestPrintStatus` in [PrintMonitorFunctions.cs](../src/Dashboard.Api/Functions/PrintMonitorFunctions.cs)
- **Auth:** Requires constant-time `X-Webhook-Secret: <BambuWebhookSecret>` OR `ApiAuthGuard` (`401`/`403` on failure).
- **Body:** `PrintStatusDto` JSON payload from Home Assistant / BamBuddy MQTT webhook or the dashboard's **Simulate MQTT Push** action.
