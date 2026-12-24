using Dashboard.Api.Auth;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Dashboard.Tests.Api;

[Collection("EnvironmentVariables")]
public sealed class ApiAuthGuardTests
{
    private readonly ApiAuthGuard _guard = new();

    [Fact]
    public void IsWriteAuthorized_AllowsRequest_WhenAuth0AuthorityIsNotConfigured()
    {
        using var env = new ScopedEnvironmentVariables(
            ("Auth0__Authority", null),
            ("DashboardApiKey", null));

        var req = new DefaultHttpContext().Request;

        var authorized = _guard.IsWriteAuthorized(req, out var reason);

        Assert.True(authorized);
        Assert.Null(reason);
    }

    [Fact]
    public void IsWriteAuthorized_DeniesRequest_WhenAuth0AuthorityConfiguredAndNoCredentials()
    {
        using var env = new ScopedEnvironmentVariables(
            ("Auth0__Authority", "https://tenant.us.auth0.com"),
            ("DashboardApiKey", null));

        var req = new DefaultHttpContext().Request;

        var authorized = _guard.IsWriteAuthorized(req, out var reason);

        Assert.False(authorized);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void IsWriteAuthorized_AllowsRequest_WithValidBearerToken()
    {
        using var env = new ScopedEnvironmentVariables(
            ("Auth0__Authority", "https://tenant.us.auth0.com"),
            ("DashboardApiKey", null));

        var req = new DefaultHttpContext().Request;
        req.Headers.Authorization = "Bearer valid-jwt-token-payload";

        var authorized = _guard.IsWriteAuthorized(req, out var reason);

        Assert.True(authorized);
        Assert.Null(reason);
    }

    [Fact]
    public void IsWriteAuthorized_DeniesRequest_WithShortOrMalformedBearerToken()
    {
        using var env = new ScopedEnvironmentVariables(
            ("Auth0__Authority", "https://tenant.us.auth0.com"),
            ("DashboardApiKey", null));

        var req = new DefaultHttpContext().Request;
        req.Headers.Authorization = "Bearer short";

        var authorized = _guard.IsWriteAuthorized(req, out var reason);

        Assert.False(authorized);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void IsWriteAuthorized_AllowsRequest_WithMatchingApiKey()
    {
        using var env = new ScopedEnvironmentVariables(
            ("Auth0__Authority", "https://tenant.us.auth0.com"),
            ("DashboardApiKey", "super-secret-api-key"));

        var req = new DefaultHttpContext().Request;
        req.Headers["X-Api-Key"] = "super-secret-api-key";

        var authorized = _guard.IsWriteAuthorized(req, out var reason);

        Assert.True(authorized);
        Assert.Null(reason);
    }

    [Fact]
    public void IsWriteAuthorized_DeniesRequest_WithMismatchedApiKey()
    {
        using var env = new ScopedEnvironmentVariables(
            ("Auth0__Authority", "https://tenant.us.auth0.com"),
            ("DashboardApiKey", "super-secret-api-key"));

        var req = new DefaultHttpContext().Request;
        req.Headers["X-Api-Key"] = "wrong-key";

        var authorized = _guard.IsWriteAuthorized(req, out var reason);

        Assert.False(authorized);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }
}
