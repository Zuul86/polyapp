using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Dashboard.Api.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Dashboard.Tests.Api;

[Collection("EnvironmentVariables")]
public sealed class ApiAuthGuardTests
{
    internal const string TestClientId = "test-google-client.apps.googleusercontent.com";
    internal const string TestAllowedEmail = "owner@example.com";
    internal const string TestEdgeSecret = "edge-proxy-secret-must-be-at-least-32-bytes!";

    internal static (RSA Rsa, RsaSecurityKey Key) CreateRsaKey(string kid = "test-kid-1")
    {
        var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = kid };
        return (rsa, key);
    }

    internal static ApiAuthGuard CreateGuardWithKey(RsaSecurityKey signingKey)
    {
        var config = new OpenIdConnectConfiguration();
        config.SigningKeys.Add(signingKey);
        return new ApiAuthGuard(new StaticConfigurationManager(config));
    }

    internal static string CreateGoogleIdToken(
        SecurityKey signingKey,
        string issuer = "https://accounts.google.com",
        string audience = TestClientId,
        string email = TestAllowedEmail,
        bool emailVerified = true,
        DateTime? notBefore = null,
        DateTime? expires = null,
        string algorithm = SecurityAlgorithms.RsaSha256)
    {
        var now = DateTime.UtcNow;
        var handler = new JsonWebTokenHandler();
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = notBefore ?? now.AddMinutes(-1),
            Expires = expires ?? now.AddMinutes(30),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = "google-user-123",
                ["email"] = email,
                ["email_verified"] = emailVerified,
                ["name"] = "Test Owner"
            },
            SigningCredentials = new SigningCredentials(signingKey, algorithm)
        };
        return handler.CreateToken(descriptor);
    }

    internal static string CreateEdgeProxyToken(
        string secret = TestEdgeSecret,
        string issuer = ApiAuthGuard.EdgeProxyIssuer,
        string audience = ApiAuthGuard.EdgeProxyAudience,
        string email = TestAllowedEmail,
        bool emailVerified = true,
        DateTime? notBefore = null,
        DateTime? expires = null)
    {
        var now = DateTime.UtcNow;
        var handler = new JsonWebTokenHandler();
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = notBefore ?? now.AddSeconds(-5),
            Expires = expires ?? now.AddSeconds(55),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = "google-user-123",
                ["email"] = email,
                ["email_verified"] = emailVerified,
                ["name"] = "Test Owner"
            },
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        };
        return handler.CreateToken(descriptor);
    }

    private sealed class StaticConfigurationManager(OpenIdConnectConfiguration configuration)
        : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) =>
            Task.FromResult(configuration);

        public void RequestRefresh()
        {
        }
    }

    [Fact]
    public async Task AuthorizeAsync_AllowsRequest_WhenNoGoogleAuthEnvVarsConfiguredAndRequireAuthFalse()
    {
        using var env = new ScopedEnvironmentVariables(
            ("GoogleAuth__ClientId", null),
            ("GoogleAuth__AllowedEmails", null),
            ("GoogleAuth__EdgeProxySecret", null),
            ("GoogleAuth__RequireAuth", null),
            ("DashboardApiKey", null));

        var req = new DefaultHttpContext().Request;
        var result = await new ApiAuthGuard().AuthorizeAsync(req);

        Assert.True(result.IsAuthorized);
        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
    }

    [Fact]
    public async Task AuthorizeAsync_FailsClosedWith401_WhenRequireAuthIsTrueAndNoCredentials()
    {
        using var env = new ScopedEnvironmentVariables(
            ("GoogleAuth__ClientId", null),
            ("GoogleAuth__AllowedEmails", null),
            ("GoogleAuth__EdgeProxySecret", null),
            ("GoogleAuth__RequireAuth", "true"),
            ("DashboardApiKey", null));

        var req = new DefaultHttpContext().Request;
        var result = await new ApiAuthGuard().AuthorizeAsync(req);

        Assert.False(result.IsAuthorized);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
    }

    [Fact]
    public async Task AuthorizeAsync_AllowsValidAllowlistedGoogleRs256BearerToken()
    {
        var (rsa, key) = CreateRsaKey();
        using var _ = rsa;
        using var env = new ScopedEnvironmentVariables(
            ("GoogleAuth__ClientId", TestClientId),
            ("GoogleAuth__AllowedEmails", "other@example.com, OWNER@EXAMPLE.COM"),
            ("GoogleAuth__EdgeProxySecret", null),
            ("DashboardApiKey", null));

        var req = new DefaultHttpContext().Request;
        req.Headers.Authorization = $"Bearer {CreateGoogleIdToken(key)}";

        var result = await CreateGuardWithKey(key).AuthorizeAsync(req);

        Assert.True(result.IsAuthorized);
        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal(TestAllowedEmail, result.Email);
    }

    [Fact]
    public async Task AuthorizeAsync_RejectsInvalidSignatureWrongAudWrongIssExpiredAlgNoneAndHs256OnBearer()
    {
        var (rsa, goodKey) = CreateRsaKey("good-kid");
        var (otherRsa, wrongKey) = CreateRsaKey("good-kid");
        using var _ = rsa;
        using var __ = otherRsa;

        using var env = new ScopedEnvironmentVariables(
            ("GoogleAuth__ClientId", TestClientId),
            ("GoogleAuth__AllowedEmails", TestAllowedEmail),
            ("GoogleAuth__EdgeProxySecret", TestEdgeSecret),
            ("DashboardApiKey", null));

        var guard = CreateGuardWithKey(goodKey);

        var badTokens = new[]
        {
            CreateGoogleIdToken(wrongKey),
            CreateGoogleIdToken(goodKey, audience: "wrong-client"),
            CreateGoogleIdToken(goodKey, issuer: "https://evil.example"),
            CreateGoogleIdToken(goodKey, notBefore: DateTime.UtcNow.AddHours(-2), expires: DateTime.UtcNow.AddHours(-1)),
            CreateEdgeProxyToken(), // HS256 submitted as Google Bearer token
            $"{Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""")}.{Base64UrlEncoder.Encode("""{"iss":"https://accounts.google.com","email":"owner@example.com","email_verified":true}""")}.",
            "not-a-jwt-at-all"
        };

        foreach (var badToken in badTokens)
        {
            var req = new DefaultHttpContext().Request;
            req.Headers.Authorization = $"Bearer {badToken}";

            var result = await guard.AuthorizeAsync(req);

            Assert.False(result.IsAuthorized);
            Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
        }
    }

    [Fact]
    public async Task AuthorizeAsync_Returns403_ForUnverifiedEmailNonAllowlistedEmailOrEmptyAllowlist()
    {
        var (rsa, key) = CreateRsaKey();
        using var _ = rsa;
        var guard = CreateGuardWithKey(key);

        using (new ScopedEnvironmentVariables(
            ("GoogleAuth__ClientId", TestClientId),
            ("GoogleAuth__AllowedEmails", TestAllowedEmail),
            ("GoogleAuth__EdgeProxySecret", null)))
        {
            var unverifiedReq = new DefaultHttpContext().Request;
            unverifiedReq.Headers.Authorization = $"Bearer {CreateGoogleIdToken(key, emailVerified: false)}";
            var unverifiedResult = await guard.AuthorizeAsync(unverifiedReq);
            Assert.False(unverifiedResult.IsAuthorized);
            Assert.Equal(StatusCodes.Status403Forbidden, unverifiedResult.StatusCode);

            var outsiderReq = new DefaultHttpContext().Request;
            outsiderReq.Headers.Authorization = $"Bearer {CreateGoogleIdToken(key, email: "outsider@example.com")}";
            var outsiderResult = await guard.AuthorizeAsync(outsiderReq);
            Assert.False(outsiderResult.IsAuthorized);
            Assert.Equal(StatusCodes.Status403Forbidden, outsiderResult.StatusCode);
        }

        using (new ScopedEnvironmentVariables(
            ("GoogleAuth__ClientId", TestClientId),
            ("GoogleAuth__AllowedEmails", ""),
            ("GoogleAuth__EdgeProxySecret", null)))
        {
            var emptyAllowlistReq = new DefaultHttpContext().Request;
            emptyAllowlistReq.Headers.Authorization = $"Bearer {CreateGoogleIdToken(key)}";
            var emptyAllowlistResult = await guard.AuthorizeAsync(emptyAllowlistReq);
            Assert.False(emptyAllowlistResult.IsAuthorized);
            Assert.Equal(StatusCodes.Status403Forbidden, emptyAllowlistResult.StatusCode);
        }
    }

    [Fact]
    public async Task AuthorizeAsync_ValidatesEdgeProxyHs256Jwt_IncludingLifetimeAndAllowlist()
    {
        using var env = new ScopedEnvironmentVariables(
            ("GoogleAuth__ClientId", null),
            ("GoogleAuth__AllowedEmails", TestAllowedEmail),
            ("GoogleAuth__EdgeProxySecret", TestEdgeSecret),
            ("DashboardApiKey", null));

        var guard = new ApiAuthGuard();

        var validReq = new DefaultHttpContext().Request;
        validReq.Headers["X-Edge-Auth"] = CreateEdgeProxyToken();
        var validResult = await guard.AuthorizeAsync(validReq);
        Assert.True(validResult.IsAuthorized);
        Assert.Equal(TestAllowedEmail, validResult.Email);

        var expiredReq = new DefaultHttpContext().Request;
        expiredReq.Headers["X-Edge-Auth"] = CreateEdgeProxyToken(
            notBefore: DateTime.UtcNow.AddMinutes(-5),
            expires: DateTime.UtcNow.AddMinutes(-4));
        Assert.Equal(StatusCodes.Status401Unauthorized, (await guard.AuthorizeAsync(expiredReq)).StatusCode);

        var tooLongReq = new DefaultHttpContext().Request;
        tooLongReq.Headers["X-Edge-Auth"] = CreateEdgeProxyToken(
            notBefore: DateTime.UtcNow.AddSeconds(-5),
            expires: DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(StatusCodes.Status401Unauthorized, (await guard.AuthorizeAsync(tooLongReq)).StatusCode);

        var wrongSecretReq = new DefaultHttpContext().Request;
        wrongSecretReq.Headers["X-Edge-Auth"] = CreateEdgeProxyToken(
            secret: "completely-different-secret-at-least-32-chars!");
        Assert.Equal(StatusCodes.Status401Unauthorized, (await guard.AuthorizeAsync(wrongSecretReq)).StatusCode);

        var disallowedReq = new DefaultHttpContext().Request;
        disallowedReq.Headers["X-Edge-Auth"] = CreateEdgeProxyToken(email: "revoked@example.com");
        Assert.Equal(StatusCodes.Status403Forbidden, (await guard.AuthorizeAsync(disallowedReq)).StatusCode);

        var unverifiedReq = new DefaultHttpContext().Request;
        unverifiedReq.Headers["X-Edge-Auth"] = CreateEdgeProxyToken(emailVerified: false);
        Assert.Equal(StatusCodes.Status403Forbidden, (await guard.AuthorizeAsync(unverifiedReq)).StatusCode);
    }

    [Fact]
    public async Task AuthorizeAsync_ValidatesApiKeyUsingConstantTimeComparison()
    {
        using var env = new ScopedEnvironmentVariables(
            ("GoogleAuth__ClientId", TestClientId),
            ("GoogleAuth__AllowedEmails", TestAllowedEmail),
            ("DashboardApiKey", "super-secret-api-key"));

        var guard = new ApiAuthGuard();

        var matchReq = new DefaultHttpContext().Request;
        matchReq.Headers["X-Api-Key"] = "super-secret-api-key";
        var matchResult = await guard.AuthorizeAsync(matchReq);
        Assert.True(matchResult.IsAuthorized);
        Assert.Equal("api-key", matchResult.Email);

        var mismatchReq = new DefaultHttpContext().Request;
        mismatchReq.Headers["X-Api-Key"] = "wrong-key";
        var mismatchResult = await guard.AuthorizeAsync(mismatchReq);
        Assert.False(mismatchResult.IsAuthorized);
        Assert.Equal(StatusCodes.Status401Unauthorized, mismatchResult.StatusCode);
    }
}
