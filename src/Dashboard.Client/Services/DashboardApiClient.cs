using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dashboard.Shared.Models;

namespace Dashboard.Client.Services;

public sealed record HealthProbeResult(
    bool IsOnline,
    long LatencyMs,
    HealthStatusDto? Payload,
    string? ErrorMessage,
    bool IsStaticMode = false);

public sealed class DashboardApiClient
{
    public const string OfflineWidgetsStorageKey = "miniapp-offline-widgets";
    public const string OfflineTokensStorageKey = "miniapp-offline-tokens";
    public const string OfflinePrintFeedStorageKey = "miniapp-offline-print-feed";

    private static readonly IReadOnlyList<WidgetConfigDto> OfflineFallbackWidgets =
    [
        new WidgetConfigDto
        {
            Id = "widget-token-gen",
            Title = "3D Token Generator",
            Description = "Parametric coin & token designer with curved rim text, dual-sided relief, and split-body STL export.",
            Url = "/tools/token-generator",
            Icon = "bi-box",
            Category = "Mini-App",
            IsPrivate = false,
            IsInternal = true,
            SortOrder = 1
        },
        new WidgetConfigDto
        {
            Id = "widget-api-health",
            Title = "Azure Functions API",
            Description = "Direct JSON health endpoint running on .NET 10 Isolated Worker.",
            Url = "http://localhost:7071/api/health",
            Icon = "bi-lightning-charge",
            Category = "Backend",
            IsPrivate = false,
            IsInternal = false,
            SortOrder = 2
        },
        new WidgetConfigDto
        {
            Id = "widget-github-repo",
            Title = "MiniAppHub Repository",
            Description = "Source code, Bicep infrastructure, and GitHub Actions pipelines.",
            Url = "https://github.com/Zuul86/polyapp",
            Icon = "bi-github",
            Category = "DevOps",
            IsPrivate = false,
            IsInternal = false,
            SortOrder = 3
        },
        new WidgetConfigDto
        {
            Id = "widget-home-assistant",
            Title = "Home Assistant & BamBuddy",
            Description = "Private smart-home automation hub and Bambu Lab A1 MQTT bridge.",
            Url = "http://homeassistant.local:8123",
            Icon = "bi-house-gear",
            Category = "Self-Hosted",
            IsPrivate = true,
            IsInternal = false,
            SortOrder = 10
        }
    ];

    private readonly HttpClient _httpClient;
    private readonly ILocalFallbackStore _localStore;
    private readonly DashboardClientOptions _options;

    public DashboardApiClient(
        HttpClient httpClient,
        ILocalFallbackStore? localStore = null,
        DashboardClientOptions? options = null)
    {
        _httpClient = httpClient;
        _localStore = localStore ?? new InMemoryFallbackStore();
        _options = options ?? new DashboardClientOptions();
    }

    public bool IsStaticOnlyMode => _options.StaticOnlyMode;

    public async Task<HealthProbeResult> ProbeHealthAsync(CancellationToken cancellationToken = default)
    {
        if (_options.StaticOnlyMode)
        {
            return new HealthProbeResult(
                IsOnline: false,
                LatencyMs: 0,
                Payload: new HealthStatusDto
                {
                    Status = "Static Mode",
                    Service = "Browser Only (No Backend)",
                    Framework = ".NET 10 Blazor WASM",
                    StorageMode = "Browser localStorage",
                    UptimeSeconds = 0
                },
                ErrorMessage: null,
                IsStaticMode: true);
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var payload = await _httpClient.GetFromJsonAsync<HealthStatusDto>("api/health", cancellationToken);
            sw.Stop();
            return new HealthProbeResult(
                IsOnline: payload is not null,
                LatencyMs: sw.ElapsedMilliseconds,
                Payload: payload,
                ErrorMessage: null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new HealthProbeResult(
                IsOnline: false,
                LatencyMs: sw.ElapsedMilliseconds,
                Payload: null,
                ErrorMessage: ex.Message);
        }
    }

    public async Task<IReadOnlyList<WidgetConfigDto>> GetWidgetsAsync(bool includePrivate, CancellationToken cancellationToken = default)
    {
        if (!_options.StaticOnlyMode)
        {
            try
            {
                var url = $"api/items/{PartitionKeys.Widgets}?includePrivate={includePrivate.ToString().ToLowerInvariant()}";
                var items = await _httpClient.GetFromJsonAsync<List<WidgetConfigDto>>(url, cancellationToken);
                if (items is not null)
                {
                    return items
                        .Where(w => includePrivate || !w.IsPrivate)
                        .OrderBy(w => w.SortOrder)
                        .ToList();
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsReadFallbackException(ex))
            {
                // Fall back to localStorage / offline defaults when API host is unavailable
            }
        }

        var localWidgets = await GetOrSeedOfflineWidgetsAsync(cancellationToken);
        return localWidgets
            .Where(w => includePrivate || !w.IsPrivate)
            .OrderBy(w => w.SortOrder)
            .ToList();
    }

    public async Task<WidgetConfigDto?> SaveWidgetAsync(WidgetConfigDto widget, CancellationToken cancellationToken = default)
    {
        if (!_options.StaticOnlyMode)
        {
            try
            {
                var response = await _httpClient.PostAsJsonAsync($"api/items/{PartitionKeys.Widgets}", widget, cancellationToken);
                if (!IsHtmlResponse(response))
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadFromJsonAsync<WidgetConfigDto>(cancellationToken: cancellationToken);
                }
            }
            catch (Exception ex) when (IsBackendUnavailableException(ex, cancellationToken))
            {
                // Persist locally when backend is unreachable or returns a 5xx / SPA HTML page
            }
        }

        return await SaveOfflineWidgetAsync(widget, cancellationToken);
    }

    public async Task<bool> DeleteWidgetAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!_options.StaticOnlyMode)
        {
            try
            {
                var response = await _httpClient.DeleteAsync($"api/items/{PartitionKeys.Widgets}/{Uri.EscapeDataString(id)}", cancellationToken);
                if (!IsHtmlResponse(response) && (int)response.StatusCode < 500)
                {
                    return response.IsSuccessStatusCode;
                }
            }
            catch (Exception ex) when (IsBackendUnavailableException(ex, cancellationToken))
            {
                // Delete locally when backend is unreachable or returns a 5xx / SPA HTML page
            }
        }

        return await DeleteOfflineWidgetAsync(id, cancellationToken);
    }

    public async Task<IReadOnlyList<T>> GetItemsAsync<T>(string partitionKey, CancellationToken cancellationToken = default)
    {
        var items = await _httpClient.GetFromJsonAsync<List<T>>($"api/items/{partitionKey}", cancellationToken);
        return items ?? [];
    }

    public async Task<T?> UpsertItemAsync<T>(string partitionKey, T item, CancellationToken cancellationToken = default)
    {
        var response = await _httpClient.PostAsJsonAsync($"api/items/{partitionKey}", item, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: cancellationToken);
    }

    public async Task<bool> DeleteItemAsync(string partitionKey, string id, CancellationToken cancellationToken = default)
    {
        var response = await _httpClient.DeleteAsync($"api/items/{partitionKey}/{Uri.EscapeDataString(id)}", cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public static TokenPresetDto CreateDefaultTokenPreset() =>
        new()
        {
            Id = "preset-default-commemorative",
            Name = "Default Commemorative Coin (40mm)",
            DiameterMm = 40.0,
            ThicknessMm = 4.0,
            RimWidthMm = 2.6,
            RimReliefMm = 0.8,
            BaseColorHex = "#1d70d6",
            AccentColorHex = "#facc15",
            FrontFace = new TokenFaceReliefDto
            {
                TopRimText = "MINI APP HUB",
                BottomRimText = "3D TOKEN",
                TextSizeMm = 2.8,
                TextDepthMm = 0.8,
                Enabled = true,
                DepthMm = 0.8,
                Scale = 0.55,
                BuiltInIcon = "star"
            },
            BackFace = new TokenFaceReliefDto
            {
                TopRimText = "POLYAPP",
                BottomRimText = "2026",
                TextSizeMm = 2.8,
                TextDepthMm = 0.8,
                Enabled = false,
                DepthMm = 0.8,
                Scale = 0.55
            }
        };

    public async Task<IReadOnlyList<TokenPresetDto>> GetTokenPresetsAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.StaticOnlyMode)
        {
            try
            {
                var items = await _httpClient.GetFromJsonAsync<List<TokenPresetDto>>(
                    $"api/items/{PartitionKeys.Tokens}",
                    cancellationToken);
                if (items is { Count: > 0 })
                {
                    return items
                        .OrderByDescending(p => p.UpdatedAtUtc)
                        .ToList();
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsReadFallbackException(ex))
            {
                // Fall back to localStorage / default preset when API host is unavailable
            }
        }

        var localPresets = await GetOrSeedOfflineTokenPresetsAsync(cancellationToken);
        return localPresets
            .OrderByDescending(p => p.UpdatedAtUtc)
            .ToList();
    }

    public async Task<TokenPresetDto?> SaveTokenPresetAsync(TokenPresetDto preset, CancellationToken cancellationToken = default)
    {
        var normalized = TokenPresetValidator.Normalize(preset);

        if (!_options.StaticOnlyMode)
        {
            try
            {
                var response = await _httpClient.PostAsJsonAsync($"api/items/{PartitionKeys.Tokens}", normalized, cancellationToken);
                if (!IsHtmlResponse(response))
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadFromJsonAsync<TokenPresetDto>(cancellationToken: cancellationToken);
                }
            }
            catch (Exception ex) when (IsBackendUnavailableException(ex, cancellationToken))
            {
                // Persist locally when backend is unreachable or returns a 5xx / SPA HTML page
            }
        }

        return await SaveOfflineTokenPresetAsync(normalized, cancellationToken);
    }

    public async Task<bool> DeleteTokenPresetAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!_options.StaticOnlyMode)
        {
            try
            {
                var response = await _httpClient.DeleteAsync($"api/items/{PartitionKeys.Tokens}/{Uri.EscapeDataString(id)}", cancellationToken);
                if (!IsHtmlResponse(response) && (int)response.StatusCode < 500)
                {
                    return response.IsSuccessStatusCode;
                }
            }
            catch (Exception ex) when (IsBackendUnavailableException(ex, cancellationToken))
            {
                // Delete locally when backend is unreachable or returns a 5xx / SPA HTML page
            }
        }

        return await DeleteOfflineTokenPresetAsync(id, cancellationToken);
    }

    public async Task<PrintMonitorFeedDto> GetPrintMonitorFeedAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.StaticOnlyMode)
        {
            try
            {
                var feed = await _httpClient.GetFromJsonAsync<PrintMonitorFeedDto>("api/print-status", cancellationToken);
                if (feed is not null)
                {
                    return feed;
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsReadFallbackException(ex))
            {
                // Fall back to localStorage / sample print feed when API host is unavailable
            }
        }

        return await GetOrSeedOfflinePrintFeedAsync(cancellationToken);
    }

    public async Task<PrintStatusDto?> PostPrintStatusAsync(PrintStatusDto status, CancellationToken cancellationToken = default)
    {
        if (!_options.StaticOnlyMode)
        {
            try
            {
                var response = await _httpClient.PostAsJsonAsync("api/print-status", status, cancellationToken);
                if (!IsHtmlResponse(response))
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadFromJsonAsync<PrintStatusDto>(cancellationToken: cancellationToken);
                }
            }
            catch (Exception ex) when (IsBackendUnavailableException(ex, cancellationToken))
            {
                // Persist locally when backend is unreachable or returns a 5xx / SPA HTML page
            }
        }

        return await SaveOfflinePrintStatusAsync(status, cancellationToken);
    }

    private async Task<List<WidgetConfigDto>> GetOrSeedOfflineWidgetsAsync(CancellationToken cancellationToken)
    {
        var stored = await _localStore.GetAsync<List<WidgetConfigDto>>(OfflineWidgetsStorageKey, cancellationToken);
        return stored ?? [.. OfflineFallbackWidgets];
    }

    private async Task<WidgetConfigDto> SaveOfflineWidgetAsync(WidgetConfigDto widget, CancellationToken cancellationToken)
    {
        var saved = widget with { UpdatedAtUtc = DateTimeOffset.UtcNow };
        var widgets = await GetOrSeedOfflineWidgetsAsync(cancellationToken);
        var index = widgets.FindIndex(w => string.Equals(w.Id, saved.Id, StringComparison.Ordinal));
        if (index >= 0)
        {
            widgets[index] = saved;
        }
        else
        {
            widgets.Add(saved);
        }

        await _localStore.SetAsync(OfflineWidgetsStorageKey, widgets, cancellationToken);
        return saved;
    }

    private async Task<bool> DeleteOfflineWidgetAsync(string id, CancellationToken cancellationToken)
    {
        var widgets = await GetOrSeedOfflineWidgetsAsync(cancellationToken);
        var removed = widgets.RemoveAll(w => string.Equals(w.Id, id, StringComparison.Ordinal)) > 0;
        if (removed)
        {
            await _localStore.SetAsync(OfflineWidgetsStorageKey, widgets, cancellationToken);
        }

        return removed;
    }

    private async Task<List<TokenPresetDto>> GetOrSeedOfflineTokenPresetsAsync(CancellationToken cancellationToken)
    {
        var stored = await _localStore.GetAsync<List<TokenPresetDto>>(OfflineTokensStorageKey, cancellationToken);
        return stored is { Count: > 0 } ? stored : [CreateDefaultTokenPreset()];
    }

    private async Task<TokenPresetDto> SaveOfflineTokenPresetAsync(TokenPresetDto normalized, CancellationToken cancellationToken)
    {
        var saved = normalized with { UpdatedAtUtc = DateTimeOffset.UtcNow };
        var presets = await GetOrSeedOfflineTokenPresetsAsync(cancellationToken);
        var index = presets.FindIndex(p => string.Equals(p.Id, saved.Id, StringComparison.Ordinal));
        if (index >= 0)
        {
            presets[index] = saved;
        }
        else
        {
            presets.Insert(0, saved);
        }

        await _localStore.SetAsync(OfflineTokensStorageKey, presets, cancellationToken);
        return saved;
    }

    private async Task<bool> DeleteOfflineTokenPresetAsync(string id, CancellationToken cancellationToken)
    {
        var presets = await GetOrSeedOfflineTokenPresetsAsync(cancellationToken);
        var removed = presets.RemoveAll(p => string.Equals(p.Id, id, StringComparison.Ordinal)) > 0;
        if (removed)
        {
            if (presets.Count == 0)
            {
                presets.Add(CreateDefaultTokenPreset());
            }

            await _localStore.SetAsync(OfflineTokensStorageKey, presets, cancellationToken);
        }

        return removed;
    }

    private async Task<PrintMonitorFeedDto> GetOrSeedOfflinePrintFeedAsync(CancellationToken cancellationToken)
    {
        var stored = await _localStore.GetAsync<PrintMonitorFeedDto>(OfflinePrintFeedStorageKey, cancellationToken);
        return stored?.Current is not null ? stored : CreateDefaultOfflinePrintFeed();
    }

    private async Task<PrintStatusDto> SaveOfflinePrintStatusAsync(PrintStatusDto status, CancellationToken cancellationToken)
    {
        var stamped = status with { UpdatedAtUtc = DateTimeOffset.UtcNow };
        var existing = await GetOrSeedOfflinePrintFeedAsync(cancellationToken);
        var updatedHistory = existing.RecentJobs
            .Where(j => !string.Equals(j.Id, stamped.Id, StringComparison.Ordinal))
            .Prepend(stamped)
            .Take(20)
            .ToList();

        var updatedFeed = new PrintMonitorFeedDto
        {
            Current = stamped,
            RecentJobs = updatedHistory
        };

        await _localStore.SetAsync(OfflinePrintFeedStorageKey, updatedFeed, cancellationToken);
        return stamped;
    }

    private static PrintMonitorFeedDto CreateDefaultOfflinePrintFeed()
    {
        var fallbackCurrent = new PrintStatusDto
        {
            Id = "print-latest",
            PrinterName = "Bambu Lab A1",
            State = "Printing",
            JobName = "Dual_Split_Token_40mm_PLA.3mf",
            ProgressPercent = 68,
            CurrentLayer = 14,
            TotalLayers = 20,
            RemainingMinutes = 11,
            NozzleTempCelsius = 220.0,
            BedTempCelsius = 60.0,
            FilamentSlots =
            [
                new FilamentSlotDto { SlotIndex = 1, Material = "PLA Basic", ColorHex = "#00AE42", IsActive = true },
                new FilamentSlotDto { SlotIndex = 2, Material = "PLA Matte", ColorHex = "#1E293B", IsActive = false },
                new FilamentSlotDto { SlotIndex = 3, Material = "PETG HF", ColorHex = "#38BDF8", IsActive = false },
                new FilamentSlotDto { SlotIndex = 4, Material = "PLA Silk", ColorHex = "#F59E0B", IsActive = false }
            ]
        };

        return new PrintMonitorFeedDto
        {
            Current = fallbackCurrent,
            RecentJobs =
            [
                new PrintStatusDto
                {
                    Id = "job-history-01",
                    PrinterName = "Bambu Lab A1",
                    State = "Finished",
                    JobName = "Alignment_Pins_Test_v2.3mf",
                    ProgressPercent = 100,
                    CurrentLayer = 12,
                    TotalLayers = 12,
                    RemainingMinutes = 0,
                    UpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(-3)
                }
            ]
        };
    }

    private static bool IsHtmlResponse(HttpResponseMessage response) =>
        string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase);

    private static bool IsReadFallbackException(Exception ex) =>
        ex is HttpRequestException or JsonException or NotSupportedException or TaskCanceledException;

    private static bool IsBackendUnavailableException(Exception ex, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        return ex switch
        {
            HttpRequestException hre => hre.StatusCode is null || hre.StatusCode >= HttpStatusCode.InternalServerError,
            JsonException => true,
            NotSupportedException => true,
            TaskCanceledException => true,
            _ => false
        };
    }

    private sealed class InMemoryFallbackStore : ILocalFallbackStore
    {
        private readonly Dictionary<string, string> _entries = new(StringComparer.Ordinal);

        public ValueTask<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            if (!_entries.TryGetValue(key, out var json))
            {
                return ValueTask.FromResult<T?>(default);
            }

            return ValueTask.FromResult(JsonSerializer.Deserialize<T>(json));
        }

        public ValueTask SetAsync<T>(string key, T value, CancellationToken cancellationToken = default)
        {
            _entries[key] = JsonSerializer.Serialize(value);
            return ValueTask.CompletedTask;
        }

        public ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            _entries.Remove(key);
            return ValueTask.CompletedTask;
        }
    }
}
