using Bunit;
using Bunit.TestDoubles;
using Dashboard.Client;
using Dashboard.Client.Auth;
using Dashboard.Client.Layout;
using Dashboard.Client.Pages;
using Dashboard.Client.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dashboard.Tests.Client.Auth;

public sealed class SiteAuthGatingTests : BunitContext
{
    private sealed class StubThemeService : IThemeService
    {
        private readonly DashboardThemeDefinition _default =
            new("midnight", "Midnight Slate", "dark", "Dark cockpit", ["#0f172a", "#38bdf8"]);

        public IReadOnlyList<DashboardThemeDefinition> Themes => [_default];
        public DashboardThemeDefinition CurrentTheme => _default;
        public event Action? ThemeChanged { add { } remove { } }
        public ValueTask InitializeAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask SuspendForMiniAppAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask SetThemeAsync(string themeId, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(typeof(Home))]
    [InlineData(typeof(PrivateDashboard))]
    [InlineData(typeof(TokenGenerator))]
    [InlineData(typeof(NotFound))]
    public void AllPages_RequireAllowedUserPolicy(Type pageType)
    {
        var authorizeAttr = pageType
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .OfType<AuthorizeAttribute>()
            .SingleOrDefault();

        Assert.NotNull(authorizeAttr);
        Assert.Equal(GoogleAuthOptions.AllowedUserPolicy, authorizeAttr.Policy);
    }

    [Fact]
    public void TopBar_InEdgeSessionMode_RendersPostLogoutWhenAuthorized_AndForceLoadLoginWhenSignedOut()
    {
        var auth = this.AddAuthorization();
        auth.SetAuthorized("owner@example.com");
        auth.SetRoles(GoogleAuthOptions.AllowedUserRole);
        auth.SetPolicies(GoogleAuthOptions.AllowedUserPolicy);

        Services.AddSingleton(new GoogleAuthOptions { IsDevFallbackActive = false });
        Services.AddSingleton<IThemeService>(new StubThemeService());

        var cut = Render<CascadingAuthenticationState>(p => p.AddChildContent<TopBar>());

        var logoutForm = cut.Find("form[method='post'][action='/auth/logout']");
        Assert.NotNull(logoutForm);
        Assert.DoesNotContain("Auth0", cut.Markup, StringComparison.OrdinalIgnoreCase);

        auth.SetNotAuthorized();
        cut = Render<CascadingAuthenticationState>(p => p.AddChildContent<TopBar>());

        var loginBtn = cut.Find("button.btn-primary");
        Assert.Contains("Sign in with Google", loginBtn.TextContent);
        loginBtn.Click();

        var nav = Services.GetRequiredService<BunitNavigationManager>();
        Assert.Contains("/auth/login?returnTo=", nav.Uri);
        Assert.NotEmpty(nav.History);
        Assert.True(nav.History.Last().Options.ForceLoad);
    }

    [Fact]
    public void TopBar_InDevFallbackMode_ShowsSwitcherAndChangesMode()
    {
        var auth = this.AddAuthorization();
        auth.SetAuthorized("dev@localhost");
        var devAuth = new DevAuthStateProvider();
        Services.AddSingleton(new GoogleAuthOptions { IsDevFallbackActive = true });
        Services.AddSingleton(devAuth);
        Services.AddSingleton<IThemeService>(new StubThemeService());

        var cut = Render<CascadingAuthenticationState>(p => p.AddChildContent<TopBar>());

        Assert.Contains("Signed Out", cut.Markup);
        Assert.Contains("Allowed User", cut.Markup);
        Assert.Contains("Not Allowed", cut.Markup);
        Assert.DoesNotContain("Auth0", cut.Markup, StringComparison.OrdinalIgnoreCase);

        cut.FindAll(".dev-mode-btn")[0].Click();
        Assert.Equal(DevAuthStateProvider.DevIdentityMode.Unauthenticated, devAuth.CurrentMode);
        Assert.Contains("Signed Out", cut.Find(".dev-mode-btn.active").TextContent);

        cut.InvokeAsync(() => devAuth.SetIdentityMode(DevAuthStateProvider.DevIdentityMode.UnauthorizedGuest));
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(DevAuthStateProvider.DevIdentityMode.UnauthorizedGuest, devAuth.CurrentMode);
            Assert.Contains("Not Allowed", cut.Find(".dev-mode-btn.active").TextContent);
        });

        cut.InvokeAsync(() => devAuth.SetIdentityMode(DevAuthStateProvider.DevIdentityMode.AuthorizedOwner));
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(DevAuthStateProvider.DevIdentityMode.AuthorizedOwner, devAuth.CurrentMode);
            Assert.Contains("Allowed User", cut.Find(".dev-mode-btn.active").TextContent);
        });
    }

    [Fact]
    public void App_RendersGoogleSignInWithForceLoad_AndAccessRestrictedWithPostLogout_InEdgeSessionMode()
    {
        var auth = this.AddAuthorization();
        auth.SetNotAuthorized();
        Services.AddSingleton(new GoogleAuthOptions { IsDevFallbackActive = false });
        Services.AddSingleton<IThemeService>(new StubThemeService());

        var cut = Render<App>();
        var signInBtn = cut.Find(".auth-gate-card button.btn-primary");
        Assert.Contains("Sign in with Google", signInBtn.TextContent);
        signInBtn.Click();

        var nav = Services.GetRequiredService<BunitNavigationManager>();
        Assert.Contains("/auth/login?returnTo=", nav.Uri);
        Assert.True(nav.History.Last().Options.ForceLoad);

        auth.SetAuthorized("guest@example.com");
        auth.SetRoles("viewer");
        nav.NavigateTo("/");
        cut = Render<App>();

        Assert.Contains("Account Not on Allowed List", cut.Markup);
        Assert.NotNull(cut.Find("form[method='post'][action='/auth/logout']"));
    }

    [Fact]
    public void App_InDevFallbackMode_RendersInteractiveDevSignInButtonsWhenLockedOut()
    {
        var auth = this.AddAuthorization();
        auth.SetNotAuthorized();
        var devAuth = new DevAuthStateProvider();
        devAuth.SetIdentityMode(DevAuthStateProvider.DevIdentityMode.Unauthenticated);
        Services.AddSingleton(new GoogleAuthOptions { IsDevFallbackActive = true });
        Services.AddSingleton(devAuth);
        Services.AddSingleton<IThemeService>(new StubThemeService());

        var cut = Render<App>();

        var allowBtn = cut.Find(".auth-gate-card button.btn-primary");
        Assert.Contains("Sign in as Allowed User", allowBtn.TextContent);
        allowBtn.Click();

        Assert.Equal(DevAuthStateProvider.DevIdentityMode.AuthorizedOwner, devAuth.CurrentMode);
    }

    [Fact]
    public void NavMenu_Home_AndPrivateDashboard_ContainNoAuth0References()
    {
        var auth = this.AddAuthorization();
        auth.SetAuthorized("dev@localhost");
        auth.SetRoles(GoogleAuthOptions.AllowedUserRole);
        auth.SetPolicies(GoogleAuthOptions.AllowedUserPolicy);

        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(Array.Empty<object>())));
        Services.AddSingleton(new DashboardApiClient(new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:7071/")
        }));

        var navCut = Render<NavMenu>();
        Assert.DoesNotContain("Auth0", navCut.Markup, StringComparison.OrdinalIgnoreCase);

        var homeCut = Render<Home>();
        Assert.DoesNotContain("Auth0", homeCut.Markup, StringComparison.OrdinalIgnoreCase);

        var privateCut = Render<PrivateDashboard>();
        Assert.DoesNotContain("Auth0", privateCut.Markup, StringComparison.OrdinalIgnoreCase);
    }
}
