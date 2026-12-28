using System.Net;
using System.Text.Json;
using Dashboard.Client.Services;
using Dashboard.Shared.Models;
using Xunit;

namespace Dashboard.Tests.Client;

public sealed class DashboardApiClientTests
{
    private static DashboardApiClient CreateClient(StubHttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7071/") });

    [Fact]
    public async Task ProbeHealthAsync_ReturnsOnlineWithPayload_WhenApiReturns200()
    {
        var expected = new HealthStatusDto
        {
            Status = "Healthy",
            Service = "Dashboard.Api",
            Framework = ".NET 10.0.16",
            StorageMode = "InMemoryFallback",
            UptimeSeconds = 55
        };

        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(expected)));
        var client = CreateClient(handler);

        var result = await client.ProbeHealthAsync();

        Assert.True(result.IsOnline);
        Assert.Null(result.ErrorMessage);
        Assert.NotNull(result.Payload);
        Assert.Equal("Healthy", result.Payload.Status);
        Assert.Equal(55, result.Payload.UptimeSeconds);
        Assert.Single(handler.Requests);
        Assert.Equal("/api/health", handler.Requests[0].RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task ProbeHealthAsync_ReturnsOfflineWithError_WhenHttpRequestThrows()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("Connection refused"));
        var client = CreateClient(handler);

        var result = await client.ProbeHealthAsync();

        Assert.False(result.IsOnline);
        Assert.Null(result.Payload);
        Assert.Contains("Connection refused", result.ErrorMessage);
    }

    [Fact]
    public async Task ProbeHealthAsync_ReturnsOfflineWithError_WhenApiReturns500OrInvalidJson()
    {
        var serverErrorHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("Internal error", HttpStatusCode.InternalServerError, "text/plain")));
        var serverErrorResult = await CreateClient(serverErrorHandler).ProbeHealthAsync();

        Assert.False(serverErrorResult.IsOnline);
        Assert.Null(serverErrorResult.Payload);
        Assert.False(string.IsNullOrWhiteSpace(serverErrorResult.ErrorMessage));

        var badJsonHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("<html>Not JSON</html>", HttpStatusCode.OK, "text/html")));
        var badJsonResult = await CreateClient(badJsonHandler).ProbeHealthAsync();

        Assert.False(badJsonResult.IsOnline);
        Assert.Null(badJsonResult.Payload);
        Assert.False(string.IsNullOrWhiteSpace(badJsonResult.ErrorMessage));
    }

    [Fact]
    public async Task GetWidgetsAsync_ReturnsOrderedApiWidgets_AndRequestsIncludePrivateQueryParam()
    {
        WidgetConfigDto[] apiWidgets =
        [
            new WidgetConfigDto { Id = "w2", Title = "Second", Url = "https://b.test", SortOrder = 20, IsPrivate = false },
            new WidgetConfigDto { Id = "w1", Title = "First", Url = "https://a.test", SortOrder = 5, IsPrivate = false },
            new WidgetConfigDto { Id = "w3", Title = "Secret", Url = "https://c.test", SortOrder = 1, IsPrivate = true }
        ];

        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(apiWidgets)));
        var client = CreateClient(handler);

        var result = await client.GetWidgetsAsync(includePrivate: false);

        Assert.Equal(2, result.Count);
        Assert.Equal(["w1", "w2"], result.Select(w => w.Id).ToArray());
        Assert.Equal("/api/items/widgets", handler.Requests[0].RequestUri?.AbsolutePath);
        Assert.Equal("?includePrivate=false", handler.Requests[0].RequestUri?.Query);
    }

    [Fact]
    public async Task GetWidgetsAsync_ReturnsPublicOnlyFallback_WhenApiOfflineAndIncludePrivateFalse()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("Offline"));
        var client = CreateClient(handler);

        var result = await client.GetWidgetsAsync(includePrivate: false);

        Assert.NotEmpty(result);
        Assert.All(result, w => Assert.False(w.IsPrivate));
    }

    [Fact]
    public async Task GetWidgetsAsync_ReturnsAllFallback_WhenApiOfflineAndIncludePrivateTrue()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("Offline"));
        var client = CreateClient(handler);

        var result = await client.GetWidgetsAsync(includePrivate: true);

        Assert.Contains(result, w => w.IsPrivate);
        Assert.Contains(result, w => !w.IsPrivate);
    }

    [Fact]
    public async Task GetWidgetsAsync_FallsBackGracefully_WhenApiReturns500OrInvalidJson()
    {
        var serverErrorHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("Server Error", HttpStatusCode.InternalServerError, "text/plain")));
        var serverErrorResult = await CreateClient(serverErrorHandler).GetWidgetsAsync(includePrivate: false);

        Assert.NotEmpty(serverErrorResult);
        Assert.All(serverErrorResult, w => Assert.False(w.IsPrivate));

        var badJsonHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("<html>502 Bad Gateway</html>", HttpStatusCode.OK, "text/html")));
        var badJsonResult = await CreateClient(badJsonHandler).GetWidgetsAsync(includePrivate: false);

        Assert.NotEmpty(badJsonResult);
        Assert.All(badJsonResult, w => Assert.False(w.IsPrivate));
    }

    [Fact]
    public async Task SaveWidgetAsync_PostsToWidgetsPartition_AndReturnsSavedDto()
    {
        var widget = new WidgetConfigDto
        {
            Id = "widget-new",
            Title = "OctoPrint",
            Url = "http://octoprint.local",
            Category = "3D Printing",
            SortOrder = 4
        };

        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(widget)));
        var client = CreateClient(handler);

        var saved = await client.SaveWidgetAsync(widget);

        Assert.NotNull(saved);
        Assert.Equal("widget-new", saved.Id);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("/api/items/widgets", handler.Requests[0].RequestUri?.AbsolutePath);
        Assert.Contains("OctoPrint", handler.Requests[0].Body);
    }

    [Fact]
    public async Task DeleteWidgetAsync_SendsDeleteWithEscapedId_AndReturnsStatusSuccess()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var client = CreateClient(handler);

        var deleted = await client.DeleteWidgetAsync("widget with space");

        Assert.True(deleted);
        Assert.Equal(HttpMethod.Delete, handler.Requests[0].Method);
        Assert.Equal("/api/items/widgets/widget%20with%20space", handler.Requests[0].RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task GetPrintMonitorFeedAsync_ReturnsApiFeed_WhenOnline()
    {
        var apiFeed = new PrintMonitorFeedDto
        {
            Current = new PrintStatusDto
            {
                Id = "print-latest",
                PrinterName = "Bambu Lab A1",
                State = "Finished",
                JobName = "Custom_Coin.3mf",
                ProgressPercent = 100
            },
            RecentJobs =
            [
                new PrintStatusDto { Id = "job-10", State = "Finished", JobName = "Prev.3mf", ProgressPercent = 100 }
            ]
        };

        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(apiFeed)));
        var client = CreateClient(handler);

        var feed = await client.GetPrintMonitorFeedAsync();

        Assert.NotNull(feed.Current);
        Assert.Equal("Custom_Coin.3mf", feed.Current.JobName);
        Assert.Single(feed.RecentJobs);
    }

    [Fact]
    public async Task GetPrintMonitorFeedAsync_ReturnsFallbackFeed_WhenApiThrowsHttpRequestException()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("Offline"));
        var client = CreateClient(handler);

        var feed = await client.GetPrintMonitorFeedAsync();

        Assert.NotNull(feed.Current);
        Assert.Equal("Bambu Lab A1", feed.Current.PrinterName);
        Assert.NotEmpty(feed.RecentJobs);
    }

    [Fact]
    public async Task GetPrintMonitorFeedAsync_ReturnsFallbackFeed_WhenApiReturns500OrInvalidJson()
    {
        var serverErrorHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("Server Error", HttpStatusCode.InternalServerError, "text/plain")));
        var serverErrorFeed = await CreateClient(serverErrorHandler).GetPrintMonitorFeedAsync();

        Assert.NotNull(serverErrorFeed.Current);
        Assert.Equal("Bambu Lab A1", serverErrorFeed.Current.PrinterName);
        Assert.NotEmpty(serverErrorFeed.RecentJobs);

        var badJsonHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("{broken-json", HttpStatusCode.OK)));
        var badJsonFeed = await CreateClient(badJsonHandler).GetPrintMonitorFeedAsync();

        Assert.NotNull(badJsonFeed.Current);
        Assert.Equal("Bambu Lab A1", badJsonFeed.Current.PrinterName);
        Assert.NotEmpty(badJsonFeed.RecentJobs);
    }

    [Fact]
    public async Task GetItemsAsync_AndUpsertItemAsync_WorkForTokenPresetsPartition()
    {
        var preset = new TokenPresetDto
        {
            Id = "preset-guild",
            Name = "Guild Token 42mm",
            DiameterMm = 42.0
        };

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                return Task.FromResult(StubHttpMessageHandler.JsonResponse(new[] { preset }));
            }

            return Task.FromResult(StubHttpMessageHandler.JsonResponse(preset));
        });

        var client = CreateClient(handler);

        var listed = await client.GetItemsAsync<TokenPresetDto>(PartitionKeys.Tokens);
        var saved = await client.UpsertItemAsync(PartitionKeys.Tokens, preset);

        Assert.Single(listed);
        Assert.Equal("preset-guild", listed[0].Id);
        Assert.NotNull(saved);
        Assert.Equal(42.0, saved.DiameterMm);
        Assert.Equal("/api/items/tokens", handler.Requests[0].RequestUri?.AbsolutePath);
        Assert.Equal("/api/items/tokens", handler.Requests[1].RequestUri?.AbsolutePath);
        Assert.Equal("Guild Token 42mm", JsonSerializer.Deserialize<TokenPresetDto>(handler.Requests[1].Body!)?.Name);
    }

    [Fact]
    public async Task GetTokenPresetsAsync_ReturnsApiPresets_WhenOnline()
    {
        TokenPresetDto[] apiPresets =
        [
            new TokenPresetDto { Id = "p-old", Name = "Older", UpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(-2) },
            new TokenPresetDto { Id = "p-new", Name = "Newer", UpdatedAtUtc = DateTimeOffset.UtcNow }
        ];

        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(apiPresets)));
        var client = CreateClient(handler);

        var presets = await client.GetTokenPresetsAsync();

        Assert.Equal(2, presets.Count);
        Assert.Equal("p-new", presets[0].Id);
        Assert.Equal("/api/items/tokens", handler.Requests[0].RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task GetTokenPresetsAsync_ReturnsDefaultFallback_WhenOffline500OrInvalidJson()
    {
        var offlineHandler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("Offline"));
        var offlinePresets = await CreateClient(offlineHandler).GetTokenPresetsAsync();
        Assert.Single(offlinePresets);
        Assert.Equal("preset-default-commemorative", offlinePresets[0].Id);

        var serverErrorHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("Error", HttpStatusCode.InternalServerError, "text/plain")));
        var errorPresets = await CreateClient(serverErrorHandler).GetTokenPresetsAsync();
        Assert.Single(errorPresets);

        var badJsonHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("{broken", HttpStatusCode.OK)));
        var badJsonPresets = await CreateClient(badJsonHandler).GetTokenPresetsAsync();
        Assert.Single(badJsonPresets);
    }

    [Fact]
    public async Task SaveTokenPresetAsync_AndDeleteTokenPresetAsync_SendExpectedRequests()
    {
        var preset = new TokenPresetDto { Id = "preset with space", Name = "  Club Coin  ", DiameterMm = 200 };
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Post)
            {
                return Task.FromResult(StubHttpMessageHandler.JsonResponse(TokenPresetValidator.Normalize(preset)));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });

        var client = CreateClient(handler);

        var saved = await client.SaveTokenPresetAsync(preset);
        var deleted = await client.DeleteTokenPresetAsync("preset with space");

        Assert.NotNull(saved);
        Assert.Equal("Club Coin", saved.Name);
        Assert.Equal(100.0, saved.DiameterMm);
        Assert.True(deleted);
        Assert.Equal("/api/items/tokens", handler.Requests[0].RequestUri?.AbsolutePath);
        Assert.Equal("/api/items/tokens/preset%20with%20space", handler.Requests[1].RequestUri?.AbsolutePath);
    }

    private sealed class InMemoryTestFallbackStore : ILocalFallbackStore
    {
        private readonly Dictionary<string, string> _data = new(StringComparer.Ordinal);

        public ValueTask<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            if (!_data.TryGetValue(key, out var json))
            {
                return ValueTask.FromResult<T?>(default);
            }

            return ValueTask.FromResult(JsonSerializer.Deserialize<T>(json));
        }

        public ValueTask SetAsync<T>(string key, T value, CancellationToken cancellationToken = default)
        {
            _data[key] = JsonSerializer.Serialize(value);
            return ValueTask.CompletedTask;
        }

        public ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            _data.Remove(key);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task StaticOnlyMode_SkipsAllHttpRequests_AndPersistsWidgetsTokensAndPrintStatusInLocalStore()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("HTTP must not be called in static mode"));
        var store = new InMemoryTestFallbackStore();
        var client = new DashboardApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7071/") },
            store,
            new DashboardClientOptions { StaticOnlyMode = true });

        Assert.True(client.IsStaticOnlyMode);

        var health = await client.ProbeHealthAsync();
        Assert.True(health.IsStaticMode);
        Assert.False(health.IsOnline);
        Assert.Equal("Browser localStorage", health.Payload?.StorageMode);

        // Widgets CRUD
        var newTile = new WidgetConfigDto { Id = "w-local", Title = "Static Tile", Url = "https://static.test", SortOrder = 99 };
        await client.SaveWidgetAsync(newTile);
        var widgets = await client.GetWidgetsAsync(includePrivate: false);
        Assert.Contains(widgets, w => w.Id == "w-local");
        Assert.True(await client.DeleteWidgetAsync("w-local"));
        Assert.DoesNotContain(await client.GetWidgetsAsync(includePrivate: false), w => w.Id == "w-local");

        // Token presets CRUD
        var preset = new TokenPresetDto { Id = "p-local", Name = "  Local Coin  ", DiameterMm = 200 };
        var savedPreset = await client.SaveTokenPresetAsync(preset);
        Assert.NotNull(savedPreset);
        Assert.Equal("Local Coin", savedPreset.Name);
        Assert.Equal(100.0, savedPreset.DiameterMm);
        Assert.Contains(await client.GetTokenPresetsAsync(), p => p.Id == "p-local");
        Assert.True(await client.DeleteTokenPresetAsync("p-local"));
        Assert.DoesNotContain(await client.GetTokenPresetsAsync(), p => p.Id == "p-local");

        // Print monitor feed & simulated push
        var pushed = await client.PostPrintStatusAsync(new PrintStatusDto
        {
            Id = "sim-1",
            PrinterName = "Bambu Lab A1",
            State = "Printing",
            JobName = "Offline_Token.3mf",
            ProgressPercent = 90
        });
        Assert.NotNull(pushed);
        var feed = await client.GetPrintMonitorFeedAsync();
        Assert.Equal("Offline_Token.3mf", feed.Current?.JobName);
        Assert.Equal(90, feed.Current?.ProgressPercent);

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task OfflineFallback_PersistsWidgetSaveAndDelete_WhenApiThrowsHttpRequestException()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("Connection refused"));
        var store = new InMemoryTestFallbackStore();
        var client = new DashboardApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7071/") },
            store);

        var tile = new WidgetConfigDto { Id = "tile-offline", Title = "Offline Book", Url = "https://offline.test", SortOrder = 5 };
        var saved = await client.SaveWidgetAsync(tile);
        Assert.NotNull(saved);
        Assert.Equal("tile-offline", saved.Id);

        var loaded = await client.GetWidgetsAsync(includePrivate: false);
        Assert.Contains(loaded, w => w.Id == "tile-offline");

        var deleted = await client.DeleteWidgetAsync("tile-offline");
        Assert.True(deleted);
        Assert.DoesNotContain(await client.GetWidgetsAsync(includePrivate: false), w => w.Id == "tile-offline");
    }

    [Fact]
    public async Task OfflineFallback_PersistsTokenPresetSaveAndDelete_WhenApiOfflineOrReturnsHtml()
    {
        var htmlHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("<!doctype html><html><body>SPA</body></html>", HttpStatusCode.OK, "text/html")));
        var store = new InMemoryTestFallbackStore();
        var client = new DashboardApiClient(
            new HttpClient(htmlHandler) { BaseAddress = new Uri("https://static.netlify.app/") },
            store);

        var preset = new TokenPresetDto { Id = "preset-html", Name = "Netlify Coin", DiameterMm = 45 };
        var saved = await client.SaveTokenPresetAsync(preset);
        Assert.NotNull(saved);
        Assert.Equal("Netlify Coin", saved.Name);

        var presets = await client.GetTokenPresetsAsync();
        Assert.Contains(presets, p => p.Id == "preset-html");

        var deleted = await client.DeleteTokenPresetAsync("preset-html");
        Assert.True(deleted);
        Assert.DoesNotContain(await client.GetTokenPresetsAsync(), p => p.Id == "preset-html");
    }

    [Fact]
    public async Task OfflineFallback_UpdatesPrintFeed_WhenPostPrintStatusOffline()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("Offline"));
        var store = new InMemoryTestFallbackStore();
        var client = new DashboardApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7071/") },
            store);

        await client.PostPrintStatusAsync(new PrintStatusDto
        {
            Id = "sim-offline",
            PrinterName = "Bambu Lab A1",
            State = "Finished",
            JobName = "Offline_Sim.3mf",
            ProgressPercent = 100
        });

        var feed = await client.GetPrintMonitorFeedAsync();
        Assert.Equal("Offline_Sim.3mf", feed.Current?.JobName);
        Assert.Contains(feed.RecentJobs, j => j.Id == "sim-offline");
    }

    [Fact]
    public async Task LiveBackendAuthAndValidationErrors_AreNotMaskedByLocalFallback()
    {
        var store = new InMemoryTestFallbackStore();

        var unauthorizedHtmlHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("<html><body>401 Unauthorized</body></html>", HttpStatusCode.Unauthorized, "text/html")));
        var unauthorizedClient = new DashboardApiClient(
            new HttpClient(unauthorizedHtmlHandler) { BaseAddress = new Uri("http://localhost:7071/") },
            store);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            unauthorizedClient.GetWidgetsAsync(includePrivate: true));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            unauthorizedClient.SaveWidgetAsync(new WidgetConfigDto { Id = "w-401", Title = "Nope", Url = "https://x.test" }));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            unauthorizedClient.SaveTokenPresetAsync(new TokenPresetDto { Id = "p-401", Name = "Nope" }));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            unauthorizedClient.PostPrintStatusAsync(new PrintStatusDto { Id = "s-401", JobName = "Nope" }));
        Assert.False(await unauthorizedClient.DeleteWidgetAsync("widget-token-gen"));
        Assert.False(await unauthorizedClient.DeleteTokenPresetAsync("preset-default-commemorative"));

        // Explicit user cancellation must not silently save offline
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelHandler = new StubHttpMessageHandler((_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var cancelClient = new DashboardApiClient(
            new HttpClient(cancelHandler) { BaseAddress = new Uri("http://localhost:7071/") },
            store);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancelClient.SaveWidgetAsync(new WidgetConfigDto { Id = "w-cancel", Title = "Cancel", Url = "https://x.test" }, cts.Token));
    }
}
