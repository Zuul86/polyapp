using Microsoft.JSInterop;

namespace Dashboard.Client.Services;

public sealed class ThemeService : IThemeService
{
    public const string StorageKey = "miniapp-dashboard-theme";
    public const string DefaultThemeId = "midnight";

    private static readonly IReadOnlyList<DashboardThemeDefinition> BuiltInThemes =
    [
        new DashboardThemeDefinition(
            Id: "midnight",
            DisplayName: "Midnight Slate",
            ColorScheme: "dark",
            Description: "Deep navy cockpit with frosted top bar, cyan accents, and soft rounded cards.",
            PreviewSwatches: ["#0f172a", "#1e293b", "#38bdf8", "#22c55e"]),
        new DashboardThemeDefinition(
            Id: "paper",
            DisplayName: "Warm Paper",
            ColorScheme: "light",
            Description: "Editorial daylight studio with warm alabaster canvas, serif headings, and terracotta ink.",
            PreviewSwatches: ["#f5efe6", "#fffdf9", "#b45309", "#15803d"]),
        new DashboardThemeDefinition(
            Id: "terminal",
            DisplayName: "Phosphor Terminal",
            ColorScheme: "dark",
            Description: "Retro CRT ops console with monospace typography, razor-sharp corners, and emerald phosphor.",
            PreviewSwatches: ["#050a07", "#0a1610", "#22ff88", "#5fb887"]),
        new DashboardThemeDefinition(
            Id: "brutalist",
            DisplayName: "Neo-Brutalist Pop",
            ColorScheme: "light",
            Description: "Bold graphic poster with thick black ink outlines, hard offset shadows, and sunshine yellow.",
            PreviewSwatches: ["#f3f1e7", "#fde047", "#2563eb", "#111111"])
    ];

    private readonly IJSRuntime _jsRuntime;
    private readonly Lazy<Task<IJSObjectReference>> _moduleTask;
    private DotNetObjectReference<ThemeService>? _dotNetRef;
    private bool _initialized;

    public ThemeService(IJSRuntime jsRuntime)
    {
        _jsRuntime = jsRuntime;
        _moduleTask = new Lazy<Task<IJSObjectReference>>(
            () => _jsRuntime.InvokeAsync<IJSObjectReference>("import", "./js/themeInterop.js").AsTask());
        CurrentTheme = BuiltInThemes[0];
    }

    public IReadOnlyList<DashboardThemeDefinition> Themes => BuiltInThemes;

    public DashboardThemeDefinition CurrentTheme { get; private set; }

    public event Action? ThemeChanged;

    public async ValueTask InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _dotNetRef ??= DotNetObjectReference.Create(this);

        string? storedThemeId = null;
        try
        {
            var module = await _moduleTask.Value;
            var validIds = BuiltInThemes.Select(t => t.Id).ToArray();
            storedThemeId = await module.InvokeAsync<string?>(
                "initTheme",
                cancellationToken,
                _dotNetRef,
                StorageKey,
                validIds,
                DefaultThemeId);
        }
        catch (JSException)
        {
            // Keep default theme when JS or storage is unavailable.
        }
        catch (JSDisconnectedException)
        {
            return;
        }

        var resolved = FindTheme(storedThemeId) ?? BuiltInThemes[0];
        var changed = !string.Equals(CurrentTheme.Id, resolved.Id, StringComparison.Ordinal);
        CurrentTheme = resolved;

        await ApplyThemeToDomAsync(resolved, cancellationToken);

        if (changed)
        {
            ThemeChanged?.Invoke();
        }
    }

    public async ValueTask SuspendForMiniAppAsync(CancellationToken cancellationToken = default)
    {
        _initialized = false;

        if (!_moduleTask.IsValueCreated)
        {
            return;
        }

        try
        {
            var module = await _moduleTask.Value;
            await module.InvokeVoidAsync("enterMiniAppMode", cancellationToken);
        }
        catch (JSException)
        {
        }
        catch (JSDisconnectedException)
        {
        }
    }

    public async ValueTask SetThemeAsync(string themeId, CancellationToken cancellationToken = default)
    {
        var resolved = FindTheme(themeId);
        if (resolved is null)
        {
            return;
        }

        var changed = !string.Equals(CurrentTheme.Id, resolved.Id, StringComparison.Ordinal);
        CurrentTheme = resolved;

        await ApplyThemeToDomAsync(resolved, cancellationToken);

        if (changed)
        {
            ThemeChanged?.Invoke();
        }
    }

    [JSInvokable]
    public void OnExternalThemeChanged(string? themeId)
    {
        var resolved = FindTheme(themeId);
        if (resolved is null || string.Equals(CurrentTheme.Id, resolved.Id, StringComparison.Ordinal))
        {
            return;
        }

        CurrentTheme = resolved;
        ThemeChanged?.Invoke();
    }

    private async ValueTask ApplyThemeToDomAsync(DashboardThemeDefinition theme, CancellationToken cancellationToken)
    {
        try
        {
            var module = await _moduleTask.Value;
            await module.InvokeVoidAsync("applyTheme", cancellationToken, theme.Id, theme.ColorScheme, StorageKey);
        }
        catch (JSException)
        {
            // Preserve in-memory theme state even if storage or JS interop fails.
        }
        catch (JSDisconnectedException)
        {
            // Ignore disconnected runtime.
        }
    }

    private static DashboardThemeDefinition? FindTheme(string? themeId)
    {
        if (string.IsNullOrWhiteSpace(themeId))
        {
            return null;
        }

        return BuiltInThemes.FirstOrDefault(t => string.Equals(t.Id, themeId.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public async ValueTask DisposeAsync()
    {
        if (_moduleTask.IsValueCreated)
        {
            try
            {
                var module = await _moduleTask.Value;
                try
                {
                    await module.InvokeVoidAsync("dispose");
                }
                catch (JSDisconnectedException)
                {
                }
                catch (JSException)
                {
                }

                await module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
            catch (JSException)
            {
            }
        }

        _dotNetRef?.Dispose();
        _dotNetRef = null;
    }
}
