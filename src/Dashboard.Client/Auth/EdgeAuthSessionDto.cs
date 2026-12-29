using System.Text.Json.Serialization;

namespace Dashboard.Client.Auth;

/// <summary>
/// Session payload returned by the Netlify Edge <c>GET /auth/me</c> endpoint.
/// </summary>
public sealed record EdgeAuthSessionDto
{
    [JsonPropertyName("authenticated")]
    public bool Authenticated { get; init; }

    [JsonPropertyName("authorized")]
    public bool Authorized { get; init; }

    [JsonPropertyName("email")]
    public string? Email { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("picture")]
    public string? Picture { get; init; }

    [JsonPropertyName("provider")]
    public string? Provider { get; init; }

    [JsonPropertyName("expiresAtUtc")]
    public DateTimeOffset? ExpiresAtUtc { get; init; }

    [JsonPropertyName("apiProxyEnabled")]
    public bool ApiProxyEnabled { get; init; }
}
