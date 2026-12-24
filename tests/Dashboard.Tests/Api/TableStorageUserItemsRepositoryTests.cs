using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure;
using Azure.Core;
using Azure.Data.Tables;
using Azure.Data.Tables.Models;
using Dashboard.Api.Services;
using Dashboard.Shared.Models;
using Xunit;

namespace Dashboard.Tests.Api;

public sealed class TableStorageUserItemsRepositoryTests
{
    [Fact]
    public void StorageMode_ReturnsTableStorage()
    {
        var repo = new TableStorageUserItemsRepository(new FakeTableClient());

        Assert.Equal("TableStorage", repo.StorageMode);
    }

    [Fact]
    public async Task UpsertGetDelete_SmallPayload_StoresSinglePayload0ChunkAndRoundTrips()
    {
        var client = new FakeTableClient();
        var repo = new TableStorageUserItemsRepository(client);

        using var input = JsonDocument.Parse("""{"id":"widget-1","title":"Test Tile","url":"https://example.com","sortOrder":2}""");
        var saved = await repo.UpsertAsync("WIDGETS", input.RootElement);

        Assert.Equal("widget-1", saved.GetProperty("id").GetString());
        Assert.Equal(PartitionKeys.Widgets, saved.GetProperty("partitionKey").GetString());
        Assert.True(DateTimeOffset.TryParse(saved.GetProperty("updatedAtUtc").GetString(), out _));

        var rawEntity = client.GetRawEntity(PartitionKeys.Widgets, "widget-1");
        Assert.NotNull(rawEntity);
        Assert.Equal(1, rawEntity.GetInt32("PayloadChunkCount"));
        Assert.True(rawEntity.ContainsKey("Payload0"));
        Assert.False(rawEntity.ContainsKey("Payload1"));

        var fetched = await repo.GetByIdAsync(PartitionKeys.Widgets, "widget-1");
        Assert.NotNull(fetched);
        Assert.Equal("Test Tile", fetched.Value.GetProperty("title").GetString());

        Assert.True(await repo.DeleteAsync(PartitionKeys.Widgets, "widget-1"));
        Assert.False(await repo.DeleteAsync(PartitionKeys.Widgets, "widget-1"));
        Assert.Null(await repo.GetByIdAsync(PartitionKeys.Widgets, "widget-1"));
    }

    [Fact]
    public async Task UpsertAndGet_LargePayload_ChunksAcross32kCharPropertiesAndReassemblesExactJson()
    {
        var client = new FakeTableClient();
        var repo = new TableStorageUserItemsRepository(client);

        var largeAsset = "data:image/svg+xml;base64," + new string('A', 75_000);
        using var input = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            id = "preset-large",
            name = "Large Artwork Token",
            assetDataUri = largeAsset
        }));

        await repo.UpsertAsync(PartitionKeys.Tokens, input.RootElement);

        var rawEntity = client.GetRawEntity(PartitionKeys.Tokens, "preset-large");
        Assert.NotNull(rawEntity);
        var chunkCount = rawEntity.GetInt32("PayloadChunkCount");
        Assert.Equal(3, chunkCount);

        for (var i = 0; i < chunkCount; i++)
        {
            var chunk = rawEntity.GetString($"Payload{i}");
            Assert.NotNull(chunk);
            Assert.True(chunk.Length <= TableStorageUserItemsRepository.MaxChunkChars);
        }

        var fetched = await repo.GetByIdAsync(PartitionKeys.Tokens, "preset-large");
        Assert.NotNull(fetched);
        Assert.Equal(largeAsset, fetched.Value.GetProperty("assetDataUri").GetString());
    }

    [Fact]
    public async Task Upsert_ShrinkingMultiChunkPayload_UsesReplaceModeAndRemovesStaleChunks()
    {
        var client = new FakeTableClient();
        var repo = new TableStorageUserItemsRepository(client);

        var largeAsset = new string('B', 75_000);
        using var largeDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            id = "preset-shrink",
            name = "Big",
            assetDataUri = largeAsset
        }));
        await repo.UpsertAsync(PartitionKeys.Tokens, largeDoc.RootElement);

        var beforeShrink = client.GetRawEntity(PartitionKeys.Tokens, "preset-shrink");
        Assert.NotNull(beforeShrink);
        Assert.Equal(3, beforeShrink.GetInt32("PayloadChunkCount"));
        Assert.True(beforeShrink.ContainsKey("Payload2"));

        using var smallDoc = JsonDocument.Parse("""{"id":"preset-shrink","name":"Small"}""");
        await repo.UpsertAsync(PartitionKeys.Tokens, smallDoc.RootElement);

        Assert.Equal(TableUpdateMode.Replace, client.LastUpsertMode);
        var afterShrink = client.GetRawEntity(PartitionKeys.Tokens, "preset-shrink");
        Assert.NotNull(afterShrink);
        Assert.Equal(1, afterShrink.GetInt32("PayloadChunkCount"));
        Assert.False(afterShrink.ContainsKey("Payload1"));
        Assert.False(afterShrink.ContainsKey("Payload2"));

        var fetched = await repo.GetByIdAsync(PartitionKeys.Tokens, "preset-shrink");
        Assert.NotNull(fetched);
        Assert.Equal("Small", fetched.Value.GetProperty("name").GetString());
        Assert.False(fetched.Value.TryGetProperty("assetDataUri", out _));
    }

    [Fact]
    public async Task Upsert_PayloadExceedingMaxChunkCapacity_ThrowsArgumentExceptionBeforeTableCall()
    {
        var client = new FakeTableClient();
        var repo = new TableStorageUserItemsRepository(client);

        var oversized = new string('X', (TableStorageUserItemsRepository.MaxChunkChars * TableStorageUserItemsRepository.MaxChunkCount) + 100);
        using var input = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            id = "preset-too-big",
            blob = oversized
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => repo.UpsertAsync(PartitionKeys.Tokens, input.RootElement));
        Assert.Equal(0, client.UpsertCalls);
    }

    [Theory]
    [InlineData("bad/id")]
    [InlineData("bad\\id")]
    [InlineData("bad#id")]
    [InlineData("bad?id")]
    [InlineData("bad\nid")]
    public async Task InvalidRowKeyCharacters_ThrowsArgumentException(string invalidId)
    {
        var client = new FakeTableClient();
        var repo = new TableStorageUserItemsRepository(client);

        using var input = JsonDocument.Parse(JsonSerializer.Serialize(new { id = invalidId, title = "Invalid" }));

        await Assert.ThrowsAsync<ArgumentException>(() => repo.UpsertAsync(PartitionKeys.Widgets, input.RootElement));
        await Assert.ThrowsAsync<ArgumentException>(() => repo.GetByIdAsync(PartitionKeys.Widgets, invalidId));
        await Assert.ThrowsAsync<ArgumentException>(() => repo.DeleteAsync(PartitionKeys.Widgets, invalidId));
        Assert.Equal(0, client.UpsertCalls);
    }

    [Fact]
    public async Task ConcurrentInitialCalls_InvokeCreateIfNotExistsOnce_AndRetryAfterFailure()
    {
        var client = new FakeTableClient { FailNextCreateIfNotExists = true };
        var repo = new TableStorageUserItemsRepository(client);

        await Assert.ThrowsAsync<RequestFailedException>(() => repo.ListByPartitionAsync(PartitionKeys.Widgets));
        Assert.Equal(1, client.CreateIfNotExistsCalls);

        client.FailNextCreateIfNotExists = false;

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => repo.ListByPartitionAsync(PartitionKeys.Widgets))
            .ToArray();
        await Task.WhenAll(tasks);

        Assert.Equal(2, client.CreateIfNotExistsCalls);
    }

    [Fact]
    public async Task GetByIdAsync_MissingChunkProperty_ThrowsInvalidDataException()
    {
        var client = new FakeTableClient();
        var corrupt = new TableEntity(PartitionKeys.Tokens, "corrupt-1")
        {
            ["PayloadChunkCount"] = 2,
            ["Payload0"] = "{\"id\":\"corrupt-1\""
        };
        client.SeedRawEntity(corrupt);

        var repo = new TableStorageUserItemsRepository(client);

        await Assert.ThrowsAsync<InvalidDataException>(() => repo.GetByIdAsync(PartitionKeys.Tokens, "corrupt-1"));
    }

    [Fact]
    public async Task GetByIdAsync_NonIntChunkCountProperty_ThrowsInvalidDataException()
    {
        var client = new FakeTableClient();
        var corrupt = new TableEntity(PartitionKeys.Tokens, "corrupt-type")
        {
            ["PayloadChunkCount"] = "not-an-int",
            ["Payload0"] = "{\"id\":\"corrupt-type\"}"
        };
        client.SeedRawEntity(corrupt);

        var repo = new TableStorageUserItemsRepository(client);

        await Assert.ThrowsAsync<InvalidDataException>(() => repo.GetByIdAsync(PartitionKeys.Tokens, "corrupt-type"));
    }

    [Fact]
    public async Task RowKeyExceeding512Chars_ThrowsArgumentException_While512CharsSucceeds()
    {
        var client = new FakeTableClient();
        var repo = new TableStorageUserItemsRepository(client);

        var validId = new string('k', 512);
        using var validDoc = JsonDocument.Parse(JsonSerializer.Serialize(new { id = validId, title = "MaxLen" }));
        var saved = await repo.UpsertAsync(PartitionKeys.Widgets, validDoc.RootElement);
        Assert.Equal(validId, saved.GetProperty("id").GetString());

        var tooLongId = new string('k', 513);
        using var invalidDoc = JsonDocument.Parse(JsonSerializer.Serialize(new { id = tooLongId, title = "TooLong" }));
        await Assert.ThrowsAsync<ArgumentException>(() => repo.UpsertAsync(PartitionKeys.Widgets, invalidDoc.RootElement));
        await Assert.ThrowsAsync<ArgumentException>(() => repo.GetByIdAsync(PartitionKeys.Widgets, tooLongId));
        await Assert.ThrowsAsync<ArgumentException>(() => repo.DeleteAsync(PartitionKeys.Widgets, tooLongId));
    }

    [Fact]
    public async Task ListByPartitionAsync_OrdersBySortOrderThenUpdatedAtDesc()
    {
        var client = new FakeTableClient();
        var repo = new TableStorageUserItemsRepository(client);

        using var docZ = JsonDocument.Parse("""{"id":"a-last","title":"Last","sortOrder":50}""");
        using var docA = JsonDocument.Parse("""{"id":"z-first","title":"First","sortOrder":1}""");
        using var docNoOrderOld = JsonDocument.Parse("""{"id":"m-older","title":"NoOrderOld"}""");
        using var docNoOrderNew = JsonDocument.Parse("""{"id":"b-newer","title":"NoOrderNew"}""");

        await repo.UpsertAsync(PartitionKeys.Widgets, docZ.RootElement);
        await repo.UpsertAsync(PartitionKeys.Widgets, docA.RootElement);
        await repo.UpsertAsync(PartitionKeys.Widgets, docNoOrderOld.RootElement);
        await Task.Delay(15);
        await repo.UpsertAsync(PartitionKeys.Widgets, docNoOrderNew.RootElement);

        using var otherPartition = JsonDocument.Parse("""{"id":"tok-1","name":"IgnoreMe"}""");
        await repo.UpsertAsync(PartitionKeys.Tokens, otherPartition.RootElement);

        var widgets = await repo.ListByPartitionAsync(PartitionKeys.Widgets);

        Assert.Equal(4, widgets.Count);
        Assert.Equal("z-first", widgets[0].GetProperty("id").GetString());
        Assert.Equal("a-last", widgets[1].GetProperty("id").GetString());
        Assert.Equal("b-newer", widgets[2].GetProperty("id").GetString());
        Assert.Equal("m-older", widgets[3].GetProperty("id").GetString());
    }

    internal sealed class FakeTableClient : TableClient
    {
        private static readonly Regex PartitionFilterRegex = new(
            @"PartitionKey\s+eq\s+'([^']*)'",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly ConcurrentDictionary<(string PartitionKey, string RowKey), TableEntity> _entities = new();
        private int _createIfNotExistsCalls;
        private int _upsertCalls;

        public bool FailNextCreateIfNotExists { get; set; }
        public int CreateIfNotExistsCalls => Volatile.Read(ref _createIfNotExistsCalls);
        public int UpsertCalls => Volatile.Read(ref _upsertCalls);
        public TableUpdateMode? LastUpsertMode { get; private set; }

        public TableEntity? GetRawEntity(string partitionKey, string rowKey) =>
            _entities.TryGetValue((partitionKey, rowKey), out var entity) ? Clone(entity) : null;

        public void SeedRawEntity(TableEntity entity) =>
            _entities[(entity.PartitionKey, entity.RowKey)] = Clone(entity);

        public override async Task<Response<TableItem>> CreateIfNotExistsAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _createIfNotExistsCalls);
            await Task.Delay(10, cancellationToken);

            if (FailNextCreateIfNotExists)
            {
                throw new RequestFailedException(503, "Simulated transient table service failure.");
            }

            return Response.FromValue(TableModelFactory.TableItem("UserItems"), new FakeResponse(200));
        }

        public override Task<Response> UpsertEntityAsync<T>(
            T entity,
            TableUpdateMode mode = TableUpdateMode.Merge,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _upsertCalls);
            LastUpsertMode = mode;

            var incoming = ToTableEntity(entity);
            var key = (incoming.PartitionKey, incoming.RowKey);

            if (mode == TableUpdateMode.Replace || !_entities.TryGetValue(key, out var existing))
            {
                _entities[key] = Clone(incoming);
            }
            else
            {
                var merged = Clone(existing);
                foreach (var kvp in incoming)
                {
                    merged[kvp.Key] = kvp.Value;
                }

                _entities[key] = merged;
            }

            return Task.FromResult<Response>(new FakeResponse(204));
        }

        public override Task<Response<T>> GetEntityAsync<T>(
            string partitionKey,
            string rowKey,
            IEnumerable<string>? select = null,
            CancellationToken cancellationToken = default)
        {
            if (!_entities.TryGetValue((partitionKey, rowKey), out var entity))
            {
                throw new RequestFailedException(404, "Not found.");
            }

            var cloned = (T)(object)Clone(entity);
            return Task.FromResult(Response.FromValue(cloned, new FakeResponse(200)));
        }

        public override AsyncPageable<T> QueryAsync<T>(
            string? filter = null,
            int? maxPerPage = null,
            IEnumerable<string>? select = null,
            CancellationToken cancellationToken = default)
        {
            string? targetPartition = null;
            if (!string.IsNullOrWhiteSpace(filter))
            {
                var match = PartitionFilterRegex.Match(filter);
                if (match.Success)
                {
                    targetPartition = match.Groups[1].Value;
                }
            }

            var matching = _entities.Values
                .Where(e => targetPartition is null || string.Equals(e.PartitionKey, targetPartition, StringComparison.Ordinal))
                .OrderBy(e => e.RowKey, StringComparer.Ordinal)
                .Select(e => (T)(object)Clone(e))
                .ToList();

            var page = Page<T>.FromValues(matching, continuationToken: null, new FakeResponse(200));
            return AsyncPageable<T>.FromPages([page]);
        }

        public override Task<Response> DeleteEntityAsync(
            string partitionKey,
            string rowKey,
            ETag ifMatch = default,
            CancellationToken cancellationToken = default)
        {
            if (!_entities.TryRemove((partitionKey, rowKey), out _))
            {
                throw new RequestFailedException(404, "Not found.");
            }

            return Task.FromResult<Response>(new FakeResponse(204));
        }

        private static TableEntity ToTableEntity<T>(T entity) where T : ITableEntity
        {
            if (entity is TableEntity te)
            {
                return te;
            }

            throw new NotSupportedException($"FakeTableClient only supports TableEntity, received {typeof(T).Name}.");
        }

        private static TableEntity Clone(TableEntity source)
        {
            var copy = new TableEntity(source.PartitionKey, source.RowKey)
            {
                Timestamp = source.Timestamp,
                ETag = source.ETag
            };

            foreach (var kvp in source)
            {
                if (kvp.Key is "PartitionKey" or "RowKey" or "Timestamp" or "odata.etag")
                {
                    continue;
                }

                copy[kvp.Key] = kvp.Value;
            }

            return copy;
        }
    }

    private sealed class FakeResponse(int status) : Response
    {
        public override int Status => status;
        public override string ReasonPhrase => string.Empty;
        public override Stream? ContentStream { get; set; }
        public override string ClientRequestId { get; set; } = string.Empty;
        public override void Dispose() { }
        protected override bool ContainsHeader(string name) => false;
        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];
        protected override bool TryGetHeader(string name, out string value) { value = string.Empty; return false; }
        protected override bool TryGetHeaderValues(string name, out IEnumerable<string> values) { values = []; return false; }
    }
}
