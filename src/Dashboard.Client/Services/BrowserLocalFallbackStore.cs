using System.Text.Json;
using Microsoft.JSInterop;

namespace Dashboard.Client.Services;

public sealed class BrowserLocalFallbackStore(IJSRuntime jsRuntime) : ILocalFallbackStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, string?> _sessionCache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unsyncedKeys = new(StringComparer.Ordinal);

    public async ValueTask<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_unsyncedKeys.Contains(key))
        {
            return _sessionCache.TryGetValue(key, out var unsyncedRaw)
                ? DeserializeSafe<T>(unsyncedRaw)
                : default;
        }

        string? raw = null;
        var readFailed = false;
        try
        {
            raw = await jsRuntime.InvokeAsync<string?>("localStorage.getItem", cancellationToken, key);
        }
        catch (JSException)
        {
            readFailed = true;
        }
        catch (JSDisconnectedException)
        {
            readFailed = true;
        }

        if (readFailed)
        {
            return _sessionCache.TryGetValue(key, out var cachedRaw)
                ? DeserializeSafe<T>(cachedRaw)
                : default;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            _sessionCache.Remove(key);
            return default;
        }

        _sessionCache[key] = raw;
        return DeserializeSafe<T>(raw);
    }

    public async ValueTask SetAsync<T>(string key, T value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var json = JsonSerializer.Serialize(value, SerializerOptions);

        try
        {
            await jsRuntime.InvokeVoidAsync("localStorage.setItem", cancellationToken, key, json);
            _unsyncedKeys.Remove(key);
            _sessionCache[key] = json;
        }
        catch (JSException)
        {
            _unsyncedKeys.Add(key);
            _sessionCache[key] = json;
        }
        catch (JSDisconnectedException)
        {
            _unsyncedKeys.Add(key);
            _sessionCache[key] = json;
        }
    }

    public async ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await jsRuntime.InvokeVoidAsync("localStorage.removeItem", cancellationToken, key);
            _unsyncedKeys.Remove(key);
            _sessionCache.Remove(key);
        }
        catch (JSException)
        {
            _unsyncedKeys.Add(key);
            _sessionCache[key] = null;
        }
        catch (JSDisconnectedException)
        {
            _unsyncedKeys.Add(key);
            _sessionCache[key] = null;
        }
    }

    private static T? DeserializeSafe<T>(string? raw)
    {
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
}
