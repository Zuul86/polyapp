namespace Dashboard.Client.Auth;

/// <summary>
/// Configuration options bound from the <c>GoogleAuth</c> section in <c>wwwroot/appsettings.json</c>.
/// Contains no secrets or allowlists; enforcement happens at the Netlify Edge and Dashboard.Api.
/// </summary>
public sealed class GoogleAuthOptions
{
    public const string SectionName = "GoogleAuth";
    public const string AllowedUserPolicy = "AllowedUser";
    public const string AllowedUserRole = "allowed-user";

    public string Mode { get; set; } = "Auto";
    public string SessionEndpoint { get; set; } = "/auth/me";
    public string LoginPath { get; set; } = "/auth/login";
    public string LogoutPath { get; set; } = "/auth/logout";
    public bool UseDevAuthFallback { get; set; } = true;

    public bool IsDevFallbackActive { get; set; }

    public bool ResolveUseDevFallback(string? hostBaseAddress)
    {
        if (!Uri.TryCreate(hostBaseAddress, UriKind.Absolute, out var hostUri) ||
            !Services.DashboardClientOptions.IsLoopbackHost(hostUri.Host))
        {
            return false;
        }

        if (string.Equals(Mode, "EdgeSession", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(Mode, "DevFallback", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return UseDevAuthFallback;
    }

    public string BuildLoginUrl(string? relativeReturnTo)
    {
        var safePath = SanitizeReturnTo(relativeReturnTo);
        var loginPath = string.IsNullOrWhiteSpace(LoginPath) ? "/auth/login" : LoginPath.Trim();
        return $"{loginPath}?returnTo={Uri.EscapeDataString(safePath)}";
    }

    private static string SanitizeReturnTo(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 2048)
        {
            return "/";
        }

        if (!raw.StartsWith('/') || raw.StartsWith("//", StringComparison.Ordinal))
        {
            return "/";
        }

        if (raw.Contains('\\') || raw.Contains('\r') || raw.Contains('\n'))
        {
            return "/";
        }

        var pathOnly = raw.Split('?', '#')[0];
        if (string.Equals(pathOnly, "/auth", StringComparison.OrdinalIgnoreCase) ||
            pathOnly.StartsWith("/auth/", StringComparison.OrdinalIgnoreCase))
        {
            return "/";
        }

        return raw;
    }
}
