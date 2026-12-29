using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Dashboard.Api.Auth;

public sealed record ApiAuthResult(
    bool IsAuthorized,
    int StatusCode,
    string? Email = null,
    string? DenialReason = null)
{
    public static ApiAuthResult Allowed(string? email = null) =>
        new(true, StatusCodes.Status200OK, email);

    public static ApiAuthResult Unauthorized(string reason) =>
        new(false, StatusCodes.Status401Unauthorized, null, reason);

    public static ApiAuthResult Forbidden(string reason) =>
        new(false, StatusCodes.Status403Forbidden, null, reason);
}

/// <summary>
/// Cryptographically validates requests on all non-health endpoints.
/// Supports:
/// - Zero-config local dev bypass when all <c>GoogleAuth__*</c> env vars are empty and <c>GoogleAuth__RequireAuth</c> is not <c>"true"</c>.
/// - Constant-time <c>X-Api-Key</c> matching <c>DashboardApiKey</c>.
/// - Short-lived HS256 <c>X-Edge-Auth</c> JWTs minted by the Netlify Edge proxy (<c>GoogleAuth__EdgeProxySecret</c>).
/// - RS256 Google ID tokens via <c>Authorization: Bearer &lt;token&gt;</c> validated against Google OIDC JWKS (<c>GoogleAuth__ClientId</c>).
/// </summary>
public sealed class ApiAuthGuard
{
    public const string GoogleDiscoveryAddress = "https://accounts.google.com/.well-known/openid-configuration";
    public const string EdgeProxyIssuer = "miniapp-netlify-edge";
    public const string EdgeProxyAudience = "dashboard-api";
    public const int MaxEdgeTokenLifetimeSeconds = 120;

    private const int MinEdgeProxySecretBytes = 32;

    private static readonly string[] GoogleValidIssuers =
    [
        "https://accounts.google.com",
        "accounts.google.com"
    ];

    private readonly IConfigurationManager<OpenIdConnectConfiguration> _oidcConfigManager;

    public ApiAuthGuard()
        : this(new ConfigurationManager<OpenIdConnectConfiguration>(
            GoogleDiscoveryAddress,
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever { RequireHttps = true }))
    {
    }

    public ApiAuthGuard(IConfigurationManager<OpenIdConnectConfiguration> oidcConfigManager)
    {
        _oidcConfigManager = oidcConfigManager ?? throw new ArgumentNullException(nameof(oidcConfigManager));
    }

    public async Task<ApiAuthResult> AuthorizeAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        var clientId = Environment.GetEnvironmentVariable("GoogleAuth__ClientId")?.Trim();
        var allowedEmailsRaw = Environment.GetEnvironmentVariable("GoogleAuth__AllowedEmails");
        var edgeProxySecret = Environment.GetEnvironmentVariable("GoogleAuth__EdgeProxySecret");
        var requireAuth = Environment.GetEnvironmentVariable("GoogleAuth__RequireAuth");
        var expectedApiKey = Environment.GetEnvironmentVariable("DashboardApiKey");

        var isAuthEnabled =
            !string.IsNullOrWhiteSpace(clientId) ||
            !string.IsNullOrWhiteSpace(allowedEmailsRaw) ||
            !string.IsNullOrWhiteSpace(edgeProxySecret) ||
            string.Equals(requireAuth, "true", StringComparison.OrdinalIgnoreCase);

        if (!isAuthEnabled)
        {
            return ApiAuthResult.Allowed("local-dev");
        }

        if (!string.IsNullOrWhiteSpace(expectedApiKey) &&
            request.Headers.TryGetValue("X-Api-Key", out var providedApiKey) &&
            FixedTimeEqualsSecret(expectedApiKey, providedApiKey.ToString()))
        {
            return ApiAuthResult.Allowed("api-key");
        }

        var allowedEmails = ParseAllowedEmails(allowedEmailsRaw);

        if (request.Headers.TryGetValue("X-Edge-Auth", out var edgeHeader))
        {
            return await ValidateEdgeProxyJwtAsync(edgeHeader.ToString(), edgeProxySecret, allowedEmails);
        }

        if (request.Headers.TryGetValue("Authorization", out var authHeader))
        {
            return await ValidateGoogleBearerTokenAsync(authHeader.ToString(), clientId, allowedEmails, cancellationToken);
        }

        return ApiAuthResult.Unauthorized("Authentication required.");
    }

    public static bool FixedTimeEqualsSecret(string expected, string provided)
    {
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(expectedHash, providedHash);
    }

    private static HashSet<string> ParseAllowedEmails(string? raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return set;
        }

        foreach (var entry in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            set.Add(entry);
        }

        return set;
    }

    private static async Task<ApiAuthResult> ValidateEdgeProxyJwtAsync(
        string token,
        string? edgeProxySecret,
        HashSet<string> allowedEmails)
    {
        token = token.Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            return ApiAuthResult.Unauthorized("Missing X-Edge-Auth token.");
        }

        if (string.IsNullOrWhiteSpace(edgeProxySecret) ||
            Encoding.UTF8.GetByteCount(edgeProxySecret) < MinEdgeProxySecretBytes)
        {
            return ApiAuthResult.Unauthorized("Edge proxy authentication is not configured.");
        }

        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        var validationParams = new TokenValidationParameters
        {
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidIssuer = EdgeProxyIssuer,
            ValidateAudience = true,
            ValidAudience = EdgeProxyAudience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(edgeProxySecret)),
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        var result = await handler.ValidateTokenAsync(token, validationParams);
        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt)
        {
            return ApiAuthResult.Unauthorized("Invalid or expired X-Edge-Auth token.");
        }

        if (jwt.ValidFrom == DateTime.MinValue ||
            jwt.ValidTo == DateTime.MinValue ||
            jwt.ValidTo - jwt.ValidFrom > TimeSpan.FromSeconds(MaxEdgeTokenLifetimeSeconds))
        {
            return ApiAuthResult.Unauthorized("X-Edge-Auth token lifetime exceeds maximum allowed duration.");
        }

        return EvaluateEmailAllowlist(jwt, allowedEmails);
    }

    private async Task<ApiAuthResult> ValidateGoogleBearerTokenAsync(
        string authHeaderValue,
        string? clientId,
        HashSet<string> allowedEmails,
        CancellationToken cancellationToken)
    {
        if (!authHeaderValue.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return ApiAuthResult.Unauthorized("Invalid Authorization header scheme.");
        }

        var token = authHeaderValue["Bearer ".Length..].Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            return ApiAuthResult.Unauthorized("Missing Bearer token.");
        }

        if (string.IsNullOrWhiteSpace(clientId))
        {
            return ApiAuthResult.Unauthorized("Google Bearer token authentication is not configured.");
        }

        OpenIdConnectConfiguration config;
        try
        {
            config = await _oidcConfigManager.GetConfigurationAsync(cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return ApiAuthResult.Unauthorized("Unable to retrieve Google OIDC signing keys.");
        }

        var result = await ValidateGoogleJwtWithKeysAsync(token, clientId, config.SigningKeys);
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            _oidcConfigManager.RequestRefresh();
            try
            {
                config = await _oidcConfigManager.GetConfigurationAsync(cancellationToken);
                result = await ValidateGoogleJwtWithKeysAsync(token, clientId, config.SigningKeys);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return ApiAuthResult.Unauthorized("Unable to refresh Google OIDC signing keys.");
            }
        }

        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt)
        {
            return ApiAuthResult.Unauthorized("Invalid or expired Google ID token.");
        }

        return EvaluateEmailAllowlist(jwt, allowedEmails);
    }

    private static Task<TokenValidationResult> ValidateGoogleJwtWithKeysAsync(
        string token,
        string clientId,
        ICollection<SecurityKey> signingKeys)
    {
        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        var validationParams = new TokenValidationParameters
        {
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateIssuer = true,
            ValidIssuers = GoogleValidIssuers,
            ValidateAudience = true,
            ValidAudience = clientId,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = signingKeys,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(60)
        };

        return handler.ValidateTokenAsync(token, validationParams);
    }

    private static ApiAuthResult EvaluateEmailAllowlist(JsonWebToken jwt, HashSet<string> allowedEmails)
    {
        if (!IsEmailVerified(jwt))
        {
            return ApiAuthResult.Forbidden("Google account email must be verified.");
        }

        if (!jwt.TryGetPayloadValue<string>("email", out var rawEmail) || string.IsNullOrWhiteSpace(rawEmail))
        {
            return ApiAuthResult.Forbidden("Token does not contain an email claim.");
        }

        var email = rawEmail.Trim().ToLowerInvariant();
        if (allowedEmails.Count == 0 || !allowedEmails.Contains(email))
        {
            return ApiAuthResult.Forbidden("Account is not authorized to access this API.");
        }

        return ApiAuthResult.Allowed(email);
    }

    private static bool IsEmailVerified(JsonWebToken jwt) =>
        (jwt.TryGetPayloadValue<bool>("email_verified", out var boolVerified) && boolVerified) ||
        (jwt.TryGetPayloadValue<string>("email_verified", out var strVerified) &&
         string.Equals(strVerified, "true", StringComparison.OrdinalIgnoreCase));
}
