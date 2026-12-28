namespace Dashboard.Client.Services;

public sealed record DashboardClientOptions
{
    public bool StaticOnlyMode { get; init; }

    public static DashboardClientOptions Resolve(
        string? apiBaseUrl,
        string? hostBaseAddress,
        bool useStaticFallbackMode)
    {
        if (useStaticFallbackMode || string.IsNullOrWhiteSpace(apiBaseUrl))
        {
            return new DashboardClientOptions { StaticOnlyMode = true };
        }

        if (Uri.TryCreate(apiBaseUrl, UriKind.Absolute, out var apiUri) &&
            Uri.TryCreate(hostBaseAddress, UriKind.Absolute, out var hostUri) &&
            IsLoopbackHost(apiUri.Host) &&
            !IsLoopbackHost(hostUri.Host))
        {
            return new DashboardClientOptions { StaticOnlyMode = true };
        }

        return new DashboardClientOptions { StaticOnlyMode = false };
    }

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var trimmed = host.Trim().Trim('[', ']');
        return trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase)
               || trimmed.Equals("127.0.0.1", StringComparison.Ordinal)
               || trimmed.Equals("::1", StringComparison.Ordinal)
               || trimmed.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }
}
