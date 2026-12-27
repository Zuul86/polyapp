namespace Dashboard.Client.Services;

public sealed record DashboardThemeDefinition(
    string Id,
    string DisplayName,
    string ColorScheme,
    string Description,
    string[] PreviewSwatches);
