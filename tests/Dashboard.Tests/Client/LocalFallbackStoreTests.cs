using Bunit;
using Dashboard.Client.Services;
using Dashboard.Shared.Models;
using Microsoft.JSInterop;
using Xunit;

namespace Dashboard.Tests.Client;

public sealed class LocalFallbackStoreTests : BunitContext
{
    [Fact]
    public void Resolve_EnablesStaticMode_WhenFlagTrueOrApiBlankOrLoopbackApiOnRemoteHost()
    {
        Assert.True(DashboardClientOptions.Resolve("http://localhost:7071", "http://localhost:5215/", useStaticFallbackMode: true).StaticOnlyMode);
        Assert.True(DashboardClientOptions.Resolve("", "http://localhost:5215/", useStaticFallbackMode: false).StaticOnlyMode);
        Assert.True(DashboardClientOptions.Resolve("   ", "https://miniapp.netlify.app/", useStaticFallbackMode: false).StaticOnlyMode);
        Assert.True(DashboardClientOptions.Resolve(null, "https://miniapp.netlify.app/", useStaticFallbackMode: false).StaticOnlyMode);
        Assert.True(DashboardClientOptions.Resolve("http://localhost:7071", "https://miniapp.netlify.app/", useStaticFallbackMode: false).StaticOnlyMode);
        Assert.True(DashboardClientOptions.Resolve("http://127.0.0.1:7071", "https://miniapp.netlify.app/", useStaticFallbackMode: false).StaticOnlyMode);
    }

    [Fact]
    public void Resolve_KeepsApiMode_WhenLocalDevOrRemoteApiConfigured()
    {
        Assert.False(DashboardClientOptions.Resolve("http://localhost:7071", "http://localhost:5215/", useStaticFallbackMode: false).StaticOnlyMode);
        Assert.False(DashboardClientOptions.Resolve("http://127.0.0.1:7071", "http://127.0.0.1:5215/", useStaticFallbackMode: false).StaticOnlyMode);
        Assert.False(DashboardClientOptions.Resolve("https://api.example.com", "https://miniapp.netlify.app/", useStaticFallbackMode: false).StaticOnlyMode);
        Assert.False(DashboardClientOptions.Resolve("https://api.example.com", "http://localhost:5215/", useStaticFallbackMode: false).StaticOnlyMode);
    }

    [Fact]
    public async Task BrowserLocalFallbackStore_RoundTripsJsonThroughLocalStorage()
    {
        var backing = new Dictionary<string, string?>();
        JSInterop.Setup<string?>("localStorage.getItem", _ => true)
            .SetResult(null);
        JSInterop.SetupVoid("localStorage.setItem", inv =>
        {
            backing[(string)inv.Arguments[0]!] = (string?)inv.Arguments[1];
            return true;
        }).SetVoidResult();
        JSInterop.SetupVoid("localStorage.removeItem", inv =>
        {
            backing.Remove((string)inv.Arguments[0]!);
            return true;
        }).SetVoidResult();

        var store = new BrowserLocalFallbackStore(JSInterop.JSRuntime);
        var payload = new List<WidgetConfigDto>
        {
            new() { Id = "w1", Title = "Local Tile", Url = "https://example.com" }
        };

        await store.SetAsync("test-widgets", payload);
        Assert.True(backing.ContainsKey("test-widgets"));

        // Configure a fresh store instance reading back the persisted JSON
        JSInterop.Setup<string?>("localStorage.getItem", "test-widgets")
            .SetResult(backing["test-widgets"]);

        var freshStore = new BrowserLocalFallbackStore(JSInterop.JSRuntime);
        var loaded = await freshStore.GetAsync<List<WidgetConfigDto>>("test-widgets");

        Assert.NotNull(loaded);
        Assert.Single(loaded);
        Assert.Equal("Local Tile", loaded[0].Title);

        await freshStore.RemoveAsync("test-widgets");
        Assert.False(backing.ContainsKey("test-widgets"));
    }

    [Fact]
    public async Task BrowserLocalFallbackStore_ReturnsDefault_WhenStoredJsonIsCorrupted()
    {
        JSInterop.Setup<string?>("localStorage.getItem", "corrupt-key")
            .SetResult("{not valid json!!!");

        var store = new BrowserLocalFallbackStore(JSInterop.JSRuntime);
        var loaded = await store.GetAsync<List<WidgetConfigDto>>("corrupt-key");

        Assert.Null(loaded);
    }

    [Fact]
    public async Task BrowserLocalFallbackStore_FallsBackToSessionMemory_WhenLocalStorageThrowsJSException()
    {
        JSInterop.Setup<string?>("localStorage.getItem", _ => true)
            .SetException(new JSException("SecurityError: localStorage blocked"));
        JSInterop.SetupVoid("localStorage.setItem", _ => true)
            .SetException(new JSException("QuotaExceededError"));
        JSInterop.SetupVoid("localStorage.removeItem", _ => true)
            .SetException(new JSException("SecurityError"));

        var store = new BrowserLocalFallbackStore(JSInterop.JSRuntime);
        var item = new WidgetConfigDto { Id = "w-mem", Title = "Session Only", Url = "https://session.test" };

        await store.SetAsync("mem-key", item);
        var loaded = await store.GetAsync<WidgetConfigDto>("mem-key");

        Assert.NotNull(loaded);
        Assert.Equal("Session Only", loaded.Title);

        await store.RemoveAsync("mem-key");
        Assert.Null(await store.GetAsync<WidgetConfigDto>("mem-key"));
    }

    [Fact]
    public async Task BrowserLocalFallbackStore_ReturnsSessionValue_WhenSetItemThrowsQuotaExceededOverStaleLocalStorage()
    {
        var staleJson = """{"id":"w1","title":"Stale Value","url":"https://old.test"}""";
        JSInterop.Setup<string?>("localStorage.getItem", "quota-key").SetResult(staleJson);
        JSInterop.SetupVoid("localStorage.setItem", _ => true)
            .SetException(new JSException("QuotaExceededError"));
        JSInterop.SetupVoid("localStorage.removeItem", _ => true)
            .SetException(new JSException("SecurityError"));

        var store = new BrowserLocalFallbackStore(JSInterop.JSRuntime);
        await store.SetAsync("quota-key", new WidgetConfigDto { Id = "w1", Title = "Fresh In-Memory", Url = "https://new.test" });

        var loaded = await store.GetAsync<WidgetConfigDto>("quota-key");
        Assert.NotNull(loaded);
        Assert.Equal("Fresh In-Memory", loaded.Title);

        await store.RemoveAsync("quota-key");
        Assert.Null(await store.GetAsync<WidgetConfigDto>("quota-key"));
    }

    [Fact]
    public async Task BrowserLocalFallbackStore_DoesNotResurrectExternallyClearedLocalStorageKey()
    {
        JSInterop.SetupVoid("localStorage.setItem", _ => true).SetVoidResult();

        var store = new BrowserLocalFallbackStore(JSInterop.JSRuntime);
        await store.SetAsync("sync-key", new WidgetConfigDto { Id = "w1", Title = "Synced", Url = "https://a.test" });

        // Simulate user clearing site storage externally
        JSInterop.Setup<string?>("localStorage.getItem", "sync-key").SetResult(null);

        var loaded = await store.GetAsync<WidgetConfigDto>("sync-key");
        Assert.Null(loaded);
    }
}
