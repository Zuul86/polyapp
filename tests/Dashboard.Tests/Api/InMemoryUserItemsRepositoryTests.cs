using System.Text.Json;
using Dashboard.Api.Services;
using Dashboard.Shared.Models;
using Xunit;

namespace Dashboard.Tests.Api;

public sealed class InMemoryUserItemsRepositoryTests
{
    [Fact]
    public async Task Constructor_SeedsDefaultWidgetsTokenPresetAndPrintHistory()
    {
        var repo = new InMemoryUserItemsRepository();

        Assert.Equal("InMemoryFallback", repo.StorageMode);

        var widgets = await repo.ListByPartitionAsync(PartitionKeys.Widgets);
        var tokens = await repo.ListByPartitionAsync(PartitionKeys.Tokens);
        var printHistory = await repo.ListByPartitionAsync(PartitionKeys.PrintHistory);

        Assert.Equal(6, widgets.Count);
        Assert.Single(tokens);
        Assert.Equal(3, printHistory.Count);
    }

    [Fact]
    public async Task ListByPartitionAsync_OrdersBySortOrderThenUpdatedAtDesc()
    {
        var repo = new InMemoryUserItemsRepository();

        using var docA = JsonDocument.Parse("""{"id":"w-late","title":"Late","url":"https://example.com/2","sortOrder":200}""");
        using var docB = JsonDocument.Parse("""{"id":"w-first","title":"First","url":"https://example.com/0","sortOrder":0}""");

        await repo.UpsertAsync(PartitionKeys.Widgets, docA.RootElement);
        await repo.UpsertAsync(PartitionKeys.Widgets, docB.RootElement);

        var widgets = await repo.ListByPartitionAsync(PartitionKeys.Widgets);

        Assert.Equal("w-first", widgets[0].GetProperty("id").GetString());
        Assert.Equal("w-late", widgets[^1].GetProperty("id").GetString());
    }

    [Fact]
    public async Task UpsertAsync_GeneratesIdNormalizesPartitionKeyAndStampsUpdatedAtUtc()
    {
        var repo = new InMemoryUserItemsRepository();
        using var doc = JsonDocument.Parse("""{"title":"Generated Id Tile","url":"https://example.com"}""");

        var saved = await repo.UpsertAsync("WIDGETS", doc.RootElement);

        var id = saved.GetProperty("id").GetString();
        Assert.False(string.IsNullOrWhiteSpace(id));
        Assert.Equal(PartitionKeys.Widgets, saved.GetProperty("partitionKey").GetString());
        Assert.True(DateTimeOffset.TryParse(saved.GetProperty("updatedAtUtc").GetString(), out _));

        var fetched = await repo.GetByIdAsync(PartitionKeys.Widgets, id!);
        Assert.NotNull(fetched);
        Assert.Equal("Generated Id Tile", fetched.Value.GetProperty("title").GetString());
    }

    [Fact]
    public async Task UpsertGetDelete_Lifecycle_WorksEndToEnd()
    {
        var repo = new InMemoryUserItemsRepository();
        using var doc = JsonDocument.Parse("""{"id":"preset-custom","name":"Custom Token"}""");

        var saved = await repo.UpsertAsync(PartitionKeys.Tokens, doc.RootElement);
        Assert.Equal("preset-custom", saved.GetProperty("id").GetString());

        var fetched = await repo.GetByIdAsync(PartitionKeys.Tokens, "preset-custom");
        Assert.NotNull(fetched);
        Assert.Equal("Custom Token", fetched.Value.GetProperty("name").GetString());

        Assert.True(await repo.DeleteAsync(PartitionKeys.Tokens, "preset-custom"));
        Assert.False(await repo.DeleteAsync(PartitionKeys.Tokens, "preset-custom"));
        Assert.Null(await repo.GetByIdAsync(PartitionKeys.Tokens, "preset-custom"));
    }

    [Fact]
    public async Task UpsertAsync_PayloadExceedingMaxTableStorageCapacity_ThrowsArgumentException()
    {
        var repo = new InMemoryUserItemsRepository();
        var oversized = new string('X', (TableStorageUserItemsRepository.MaxChunkChars * TableStorageUserItemsRepository.MaxChunkCount) + 100);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { id = "preset-oversized", blob = oversized }));

        await Assert.ThrowsAsync<ArgumentException>(() => repo.UpsertAsync(PartitionKeys.Tokens, doc.RootElement));
        Assert.Null(await repo.GetByIdAsync(PartitionKeys.Tokens, "preset-oversized"));
    }
}
