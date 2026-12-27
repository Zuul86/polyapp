namespace Dashboard.Client.Services;

public interface IThemeService : IAsyncDisposable
{
    IReadOnlyList<DashboardThemeDefinition> Themes { get; }

    DashboardThemeDefinition CurrentTheme { get; }

    event Action? ThemeChanged;

    ValueTask InitializeAsync(CancellationToken cancellationToken = default);

    ValueTask SuspendForMiniAppAsync(CancellationToken cancellationToken = default);

    ValueTask SetThemeAsync(string themeId, CancellationToken cancellationToken = default);
}
