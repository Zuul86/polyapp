using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Authorization;

namespace Dashboard.Client.Auth;

/// <summary>
/// Reads the verified Google OAuth session from the same-origin Netlify Edge <c>/auth/me</c> endpoint.
/// Fails closed (anonymous principal) on 401, non-JSON responses, or network failures.
/// </summary>
public sealed class EdgeSessionAuthStateProvider : AuthenticationStateProvider
{
    private readonly HttpClient _sameOriginHttpClient;
    private readonly GoogleAuthOptions _options;
    private EdgeAuthSessionDto? _cachedSession;
    private bool _hasCachedSession;

    public EdgeSessionAuthStateProvider(
        HttpClient sameOriginHttpClient,
        GoogleAuthOptions options,
        EdgeAuthSessionDto? initialSession = null)
    {
        _sameOriginHttpClient = sameOriginHttpClient;
        _options = options;
        if (initialSession is not null)
        {
            _cachedSession = initialSession;
            _hasCachedSession = true;
        }
    }

    public static async Task<EdgeAuthSessionDto?> FetchSessionAsync(
        HttpClient httpClient,
        string sessionEndpoint,
        CancellationToken cancellationToken = default)
    {
        var path = string.IsNullOrWhiteSpace(sessionEndpoint) ? "/auth/me" : sessionEndpoint.TrimStart('/');
        try
        {
            using var response = await httpClient.GetAsync(path, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is null || !mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<EdgeAuthSessionDto>(cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (!_hasCachedSession)
        {
            _cachedSession = await FetchSessionAsync(_sameOriginHttpClient, _options.SessionEndpoint);
            _hasCachedSession = true;
        }

        return new AuthenticationState(BuildPrincipal(_cachedSession));
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        _cachedSession = await FetchSessionAsync(_sameOriginHttpClient, _options.SessionEndpoint, cancellationToken);
        _hasCachedSession = true;
        NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(BuildPrincipal(_cachedSession))));
    }

    private static ClaimsPrincipal BuildPrincipal(EdgeAuthSessionDto? session)
    {
        if (session is not { Authenticated: true } || string.IsNullOrWhiteSpace(session.Email))
        {
            return new ClaimsPrincipal(new ClaimsIdentity());
        }

        var email = session.Email.Trim();
        var displayName = string.IsNullOrWhiteSpace(session.Name) ? email : session.Name.Trim();

        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, displayName),
            new(ClaimTypes.Email, email),
            new("email", email),
            new("email_verified", "true")
        };

        if (!string.IsNullOrWhiteSpace(session.Picture))
        {
            claims.Add(new Claim("picture", session.Picture));
        }

        if (session.Authorized)
        {
            claims.Add(new Claim(ClaimTypes.Role, GoogleAuthOptions.AllowedUserRole));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Google-EdgeSession"));
    }
}
