using System.Text.Json;
using Microsoft.JSInterop;

namespace Dashboard.Client.Services;

public sealed class BrowserLocalFallbackStore(IJSRuntime jsRuntime) : ILocalFallbackStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, string> _sessionCache = new(StringComparer.Ordinal);

    public async ValueTask<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        string? raw = null;
        try
        {
            raw = await jsRuntime.InvokeAsync<string?>("localStorage.getItem", cancellationToken, key);
        }
        catch (JSException)
        {
            // Fall back to in-memory session cache when localStorage is blocked or unavailable.
        }
        catch (JSDisconnectedException)
        {
        }

        if (string.IsNullOrWhiteSpace(raw) && !_sessionCache.TryGetValue(key, out raw))
        {
            return default;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(raw, SerializerOptions);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public async ValueTask SetAsync<T>(string key, T value, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(value, SerializerOptions);
        _sessionCache[key] = json;

        try
        {
            await jsRuntime.InvokeVoidAsync("localStorage.setItem", cancellationToken, key, json);
        }
        catch (JSException)
        {
            // Retain in-memory session cache even when storage quota is exceeded or blocked.
        }
        catch (JSDisconnectedException)
        {
        }
    }

    public async ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _sessionCache.Remove(key);

        try
        {
            await jsRuntime.InvokeVoidAsync("localStorage.removeItem", cancellationToken, key);
        }
        catch (JSException)
        {
        }
        catch (JSDisconnectedException)
        {
        }
    }
}
