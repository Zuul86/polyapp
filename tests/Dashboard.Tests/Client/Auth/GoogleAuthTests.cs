using System.Net;
using System.Security.Claims;
using Dashboard.Client.Auth;
using Dashboard.Client.Services;
using Xunit;

namespace Dashboard.Tests.Client.Auth;

public sealed class GoogleAuthTests
{
    [Theory]
    [InlineData("https://miniapp.netlify.app/", "Auto", true, false)]
    [InlineData("https://miniapp.netlify.app/", "DevFallback", true, false)]
    [InlineData("https://miniapp.example.com/", "EdgeSession", true, false)]
    [InlineData("http://localhost:5215/", "Auto", true, true)]
    [InlineData("http://localhost:5215/", "Auto", false, false)]
    [InlineData("http://localhost:5215/", "EdgeSession", true, false)]
    [InlineData("http://127.0.0.1:5215/", "DevFallback", false, true)]
    [InlineData("http://[::1]:5215/", "Auto", true, true)]
    public void GoogleAuthOptions_ResolveUseDevFallback_DisablesDevFallbackOnNonLoopbackHosts(
        string hostBaseAddress,
        string mode,
        bool useDevAuthFallback,
        bool expected)
    {
        var options = new GoogleAuthOptions
        {
            Mode = mode,
            UseDevAuthFallback = useDevAuthFallback
        };

        Assert.Equal(expected, options.ResolveUseDevFallback(hostBaseAddress));
    }

    [Theory]
    [InlineData("/private?tab=1", "/auth/login?returnTo=%2Fprivate%3Ftab%3D1")]
    [InlineData("/tools/token-generator", "/auth/login?returnTo=%2Ftools%2Ftoken-generator")]
    [InlineData("//evil.example/path", "/auth/login?returnTo=%2F")]
    [InlineData("https://evil.example/path", "/auth/login?returnTo=%2F")]
    [InlineData("/auth/logout", "/auth/login?returnTo=%2F")]
    [InlineData("/auth", "/auth/login?returnTo=%2F")]
    [InlineData("/bad\\path", "/auth/login?returnTo=%2F")]
    [InlineData(null, "/auth/login?returnTo=%2F")]
    public void GoogleAuthOptions_BuildLoginUrl_SanitizesReturnTo(string? returnTo, string expected)
    {
        var options = new GoogleAuthOptions();
        Assert.Equal(expected, options.BuildLoginUrl(returnTo));
    }

    [Fact]
    public async Task EdgeSessionAuthStateProvider_MapsAuthorizedUnauthorizedAndFailureStates()
    {
        var authorizedHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(new EdgeAuthSessionDto
            {
                Authenticated = true,
                Authorized = true,
                Email = "owner@example.com",
                Name = "Site Owner",
                Picture = "https://lh3.googleusercontent.com/pic.png",
                Provider = "Google",
                ApiProxyEnabled = true
            })));

        var options = new GoogleAuthOptions();
        var authorizedProvider = new EdgeSessionAuthStateProvider(
            new HttpClient(authorizedHandler) { BaseAddress = new Uri("https://miniapp.netlify.app/") },
            options);

        var authState = await authorizedProvider.GetAuthenticationStateAsync();
        Assert.True(authState.User.Identity?.IsAuthenticated);
        Assert.Equal("Site Owner", authState.User.Identity?.Name);
        Assert.Equal("owner@example.com", authState.User.FindFirst(ClaimTypes.Email)?.Value);
        Assert.Equal("true", authState.User.FindFirst("email_verified")?.Value);
        Assert.True(authState.User.IsInRole(GoogleAuthOptions.AllowedUserRole));

        var unauthorizedHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(new EdgeAuthSessionDto
            {
                Authenticated = true,
                Authorized = false,
                Email = "guest@example.com",
                Name = "Guest"
            })));

        var unauthorizedProvider = new EdgeSessionAuthStateProvider(
            new HttpClient(unauthorizedHandler) { BaseAddress = new Uri("https://miniapp.netlify.app/") },
            options);

        var guestState = await unauthorizedProvider.GetAuthenticationStateAsync();
        Assert.True(guestState.User.Identity?.IsAuthenticated);
        Assert.False(guestState.User.IsInRole(GoogleAuthOptions.AllowedUserRole));

        var unauthHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        var unauthProvider = new EdgeSessionAuthStateProvider(
            new HttpClient(unauthHandler) { BaseAddress = new Uri("https://miniapp.netlify.app/") },
            options);
        Assert.False((await unauthProvider.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated == true);

        var htmlHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.RawResponse("<html>SPA</html>", HttpStatusCode.OK, "text/html")));
        var htmlProvider = new EdgeSessionAuthStateProvider(
            new HttpClient(htmlHandler) { BaseAddress = new Uri("https://miniapp.netlify.app/") },
            options);
        Assert.False((await htmlProvider.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated == true);

        var errorHandler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("offline"));
        var errorProvider = new EdgeSessionAuthStateProvider(
            new HttpClient(errorHandler) { BaseAddress = new Uri("https://miniapp.netlify.app/") },
            options);
        Assert.False((await errorProvider.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated == true);
    }

    [Fact]
    public async Task EdgeSessionAuthStateProvider_RefreshAsync_UpdatesStateAndRaisesNotification()
    {
        var signedIn = false;
        var handler = new StubHttpMessageHandler((_, _) =>
            signedIn
                ? Task.FromResult(StubHttpMessageHandler.JsonResponse(new EdgeAuthSessionDto
                {
                    Authenticated = true,
                    Authorized = true,
                    Email = "owner@example.com",
                    Name = "Owner"
                }))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        var provider = new EdgeSessionAuthStateProvider(
            new HttpClient(handler) { BaseAddress = new Uri("https://miniapp.netlify.app/") },
            new GoogleAuthOptions());

        var notified = false;
        provider.AuthenticationStateChanged += _ => notified = true;

        Assert.False((await provider.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated == true);

        signedIn = true;
        await provider.RefreshAsync();

        Assert.True(notified);
        Assert.True((await provider.GetAuthenticationStateAsync()).User.IsInRole(GoogleAuthOptions.AllowedUserRole));
    }

    [Fact]
    public async Task DevAuthStateProvider_DefaultsToAuthorizedOwner_AndSupportsSwitchingModes()
    {
        var provider = new DevAuthStateProvider();

        var initial = await provider.GetAuthenticationStateAsync();
        Assert.Equal(DevAuthStateProvider.DevIdentityMode.AuthorizedOwner, provider.CurrentMode);
        Assert.True(initial.User.Identity?.IsAuthenticated);
        Assert.True(initial.User.IsInRole(GoogleAuthOptions.AllowedUserRole));

        provider.SetIdentityMode(DevAuthStateProvider.DevIdentityMode.UnauthorizedGuest);
        var guest = await provider.GetAuthenticationStateAsync();
        Assert.True(guest.User.Identity?.IsAuthenticated);
        Assert.False(guest.User.IsInRole(GoogleAuthOptions.AllowedUserRole));

        provider.SetIdentityMode(DevAuthStateProvider.DevIdentityMode.Unauthenticated);
        var anon = await provider.GetAuthenticationStateAsync();
        Assert.False(anon.User.Identity?.IsAuthenticated == true);
    }

    [Fact]
    public void DashboardClientOptions_Resolve_SupportsEdgeApiProxyAndRelativeApiBaseUrl()
    {
        var proxied = DashboardClientOptions.Resolve(
            apiBaseUrl: "http://localhost:7071",
            hostBaseAddress: "https://miniapp.netlify.app/",
            useStaticFallbackMode: false,
            edgeApiProxyEnabled: true);
        Assert.False(proxied.StaticOnlyMode);

        var relative = DashboardClientOptions.Resolve(
            apiBaseUrl: "/",
            hostBaseAddress: "https://miniapp.netlify.app/",
            useStaticFallbackMode: false,
            edgeApiProxyEnabled: false);
        Assert.False(relative.StaticOnlyMode);

        var staticFallback = DashboardClientOptions.Resolve(
            apiBaseUrl: "http://localhost:7071",
            hostBaseAddress: "https://miniapp.netlify.app/",
            useStaticFallbackMode: false,
            edgeApiProxyEnabled: false);
        Assert.True(staticFallback.StaticOnlyMode);

        var forcedStatic = DashboardClientOptions.Resolve(
            apiBaseUrl: "/",
            hostBaseAddress: "https://miniapp.netlify.app/",
            useStaticFallbackMode: true,
            edgeApiProxyEnabled: true);
        Assert.True(forcedStatic.StaticOnlyMode);
    }
}
