using System.Net;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Data.Tables;

namespace Dashboard.Api.Services;

/// <summary>
/// Azure Table Storage implementation of <see cref="IUserItemsRepository"/> targeting table
/// <c>UserItems</c> with <c>PartitionKey = partitionKey</c> and <c>RowKey = id</c>.
/// Serialized JSON payloads are stored in 32,000-char UTF-16 string chunks (<c>Payload0..PayloadN</c>)
/// so normal items stay human-readable in one column while larger token presets stay below Table Storage's
/// 64 KB per-property limit.
/// </summary>
public sealed class TableStorageUserItemsRepository(TableClient tableClient) : IUserItemsRepository, IDisposable
{
    public const string DefaultTableName = "UserItems";
    public const int MaxChunkChars = 32_000;
    public const int MaxChunkCount = 14;

    private const string ChunkCountProperty = "PayloadChunkCount";
    private const string ChunkPropertyPrefix = "Payload";
    private const string UpdatedAtUtcProperty = "UpdatedAtUtc";

    private readonly TableClient _tableClient = tableClient ?? throw new ArgumentNullException(nameof(tableClient));
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _tableInitialized;

    public string StorageMode => "TableStorage";

    public async Task<IReadOnlyList<JsonElement>> ListByPartitionAsync(
        string partitionKey,
        CancellationToken cancellationToken = default)
    {
        await EnsureTableInitializedAsync(cancellationToken);

        var normalizedPk = partitionKey.ToLowerInvariant();
        var filter = TableClient.CreateQueryFilter($"PartitionKey eq {normalizedPk}");
        var results = new List<JsonElement>();

        await foreach (var entity in _tableClient.QueryAsync<TableEntity>(filter: filter, cancellationToken: cancellationToken))
        {
            results.Add(DeserializeEntity(entity));
        }

        return UserItemStorageHelper.OrderItems(results);
    }

    public async Task<JsonElement?> GetByIdAsync(
        string partitionKey,
        string id,
        CancellationToken cancellationToken = default)
    {
        UserItemStorageHelper.ValidateRowKey(id);
        await EnsureTableInitializedAsync(cancellationToken);

        var normalizedPk = partitionKey.ToLowerInvariant();
        try
        {
            var response = await _tableClient.GetEntityAsync<TableEntity>(
                normalizedPk,
                id,
                cancellationToken: cancellationToken);

            return DeserializeEntity(response.Value);
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<JsonElement> UpsertAsync(
        string partitionKey,
        JsonElement item,
        CancellationToken cancellationToken = default)
    {
        var normalizedPk = partitionKey.ToLowerInvariant();
        var normalizedJson = UserItemStorageHelper.NormalizeDocumentJson(
            normalizedPk,
            item,
            out var id,
            out var updatedAtUtc);

        var chunkCount = Math.Max(1, (normalizedJson.Length + MaxChunkChars - 1) / MaxChunkChars);
        if (chunkCount > MaxChunkCount)
        {
            var maxChars = MaxChunkChars * MaxChunkCount;
            throw new ArgumentException(
                $"Document payload length ({normalizedJson.Length} chars) exceeds Azure Table Storage limit of {maxChars} chars.",
                nameof(item));
        }

        await EnsureTableInitializedAsync(cancellationToken);

        var entity = new TableEntity(normalizedPk, id)
        {
            [ChunkCountProperty] = chunkCount,
            [UpdatedAtUtcProperty] = updatedAtUtc
        };

        for (var i = 0; i < chunkCount; i++)
        {
            var offset = i * MaxChunkChars;
            var length = Math.Min(MaxChunkChars, normalizedJson.Length - offset);
            entity[$"{ChunkPropertyPrefix}{i}"] = normalizedJson.Substring(offset, length);
        }

        await _tableClient.UpsertEntityAsync(entity, TableUpdateMode.Replace, cancellationToken);
        return UserItemStorageHelper.ParseClone(normalizedJson);
    }

    public async Task<bool> DeleteAsync(
        string partitionKey,
        string id,
        CancellationToken cancellationToken = default)
    {
        UserItemStorageHelper.ValidateRowKey(id);
        await EnsureTableInitializedAsync(cancellationToken);

        var normalizedPk = partitionKey.ToLowerInvariant();
        try
        {
            await _tableClient.DeleteEntityAsync(normalizedPk, id, ETag.All, cancellationToken);
            return true;
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _initLock.Dispose();
    }

    private async Task EnsureTableInitializedAsync(CancellationToken cancellationToken)
    {
        if (_tableInitialized)
        {
            return;
        }

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_tableInitialized)
            {
                return;
            }

            await _tableClient.CreateIfNotExistsAsync(cancellationToken);
            _tableInitialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private static JsonElement DeserializeEntity(TableEntity entity)
    {
        var chunkCount = entity.GetInt32(ChunkCountProperty);
        if (chunkCount is null || chunkCount <= 0 || chunkCount > MaxChunkCount)
        {
            throw new InvalidDataException(
                $"Table entity '{entity.PartitionKey}/{entity.RowKey}' has invalid or missing '{ChunkCountProperty}'.");
        }

        if (chunkCount == 1)
        {
            var singleChunk = ReadRequiredChunk(entity, 0);
            return UserItemStorageHelper.ParseClone(singleChunk);
        }

        var builder = new StringBuilder(chunkCount.Value * MaxChunkChars);
        for (var i = 0; i < chunkCount.Value; i++)
        {
            builder.Append(ReadRequiredChunk(entity, i));
        }

        return UserItemStorageHelper.ParseClone(builder.ToString());
    }

    private static string ReadRequiredChunk(TableEntity entity, int index)
    {
        var key = $"{ChunkPropertyPrefix}{index}";
        if (entity.TryGetValue(key, out var rawValue) && rawValue is string chunk)
        {
            return chunk;
        }

        throw new InvalidDataException(
            $"Table entity '{entity.PartitionKey}/{entity.RowKey}' is missing expected payload chunk '{key}'.");
    }
}
