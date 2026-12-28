using Bunit;
using Dashboard.Client.Auth;
using Dashboard.Client.Layout;
using Dashboard.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dashboard.Tests.Client.Layout;

public sealed class ThemeAndLayoutTests : BunitContext
{
    private sealed class FakeThemeService : IThemeService
    {
        private readonly List<DashboardThemeDefinition> _themes =
        [
            new("midnight", "Midnight Slate", "dark", "Dark cockpit", ["#0f172a", "#38bdf8"]),
            new("paper", "Warm Paper", "light", "Editorial daylight", ["#f5efe6", "#b45309"]),
            new("terminal", "Phosphor Terminal", "dark", "CRT console", ["#050a07", "#22ff88"]),
            new("brutalist", "Neo-Brutalist Pop", "light", "Bold poster", ["#f3f1e7", "#2563eb"])
        ];

        public IReadOnlyList<DashboardThemeDefinition> Themes => _themes;

        public DashboardThemeDefinition CurrentTheme { get; private set; }

        public int InitializeCalls { get; private set; }

        public int SuspendCalls { get; private set; }

        public List<string> SetThemeCalls { get; } = [];

        public event Action? ThemeChanged;

        public FakeThemeService()
        {
            CurrentTheme = _themes[0];
        }

        public ValueTask InitializeAsync(CancellationToken cancellationToken = default)
        {
            InitializeCalls++;
            return ValueTask.CompletedTask;
        }

        public ValueTask SuspendForMiniAppAsync(CancellationToken cancellationToken = default)
        {
            SuspendCalls++;
            return ValueTask.CompletedTask;
        }

        public ValueTask SetThemeAsync(string themeId, CancellationToken cancellationToken = default)
        {
            SetThemeCalls.Add(themeId);
            var match = _themes.FirstOrDefault(t => string.Equals(t.Id, themeId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                CurrentTheme = match;
                ThemeChanged?.Invoke();
            }

            return ValueTask.CompletedTask;
        }

        public void SimulateExternalChange(string themeId)
        {
            var match = _themes.First(t => t.Id == themeId);
            CurrentTheme = match;
            ThemeChanged?.Invoke();
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private FakeThemeService RegisterLayoutServices()
    {
        var themeService = new FakeThemeService();
        var authOptions = new GoogleAuthOptions { IsDevFallbackActive = true };
        var devAuth = new DevAuthStateProvider();

        var auth = this.AddAuthorization();
        auth.SetAuthorized("dev@localhost");
        auth.SetRoles(GoogleAuthOptions.AllowedUserRole);
        auth.SetPolicies(GoogleAuthOptions.AllowedUserPolicy);
        Services.AddSingleton<IThemeService>(themeService);
        Services.AddSingleton(authOptions);
        Services.AddSingleton(devAuth);

        return themeService;
    }

    [Fact]
    public void TopBar_RendersFourThemeOptions_AndCallsSetThemeAsyncOnChange()
    {
        var themeService = RegisterLayoutServices();

        var cut = Render<CascadingAuthenticationState>(p =>
            p.AddChildContent<TopBar>());

        var select = cut.Find("#dashboard-theme-select");
        var options = select.QuerySelectorAll("option");
        Assert.Equal(4, options.Length);
        Assert.Equal(
            ["midnight", "paper", "terminal", "brutalist"],
            options.Select(o => o.GetAttribute("value") ?? string.Empty).ToArray());

        select.Change("brutalist");

        Assert.Contains("brutalist", themeService.SetThemeCalls);
        Assert.Equal("brutalist", themeService.CurrentTheme.Id);
    }

    [Fact]
    public void MainLayout_AppliesCurrentThemeAttribute_AndUpdatesWhenThemeChanges()
    {
        var themeService = RegisterLayoutServices();

        var cut = Render<CascadingAuthenticationState>(p =>
            p.AddChildContent<MainLayout>());

        var shell = cut.Find(".dashboard-shell.dashboard-themed");
        Assert.Equal("midnight", shell.GetAttribute("data-dashboard-theme"));
        Assert.Equal(1, themeService.InitializeCalls);

        cut.InvokeAsync(() => themeService.SimulateExternalChange("paper"));

        Assert.Equal("paper", cut.Find(".dashboard-shell.dashboard-themed").GetAttribute("data-dashboard-theme"));
    }

    [Fact]
    public void MainLayout_DesktopCollapseAndMobileDrawer_AreIndependent_AndEmitStringAriaExpanded()
    {
        RegisterLayoutServices();

        var cut = Render<CascadingAuthenticationState>(p =>
            p.AddChildContent<MainLayout>());

        var desktopToggle = cut.Find(".desktop-sidebar-toggle-btn");
        var mobileToggle = cut.Find(".mobile-drawer-toggle-btn");

        Assert.Equal("true", desktopToggle.GetAttribute("aria-expanded"));
        Assert.Equal("false", mobileToggle.GetAttribute("aria-expanded"));

        // Desktop collapse does NOT open mobile drawer
        desktopToggle.Click();
        Assert.Contains("sidebar-collapsed", cut.Find(".dashboard-shell").ClassList);
        Assert.DoesNotContain("mobile-drawer-open", cut.Find(".dashboard-shell").ClassList);
        Assert.Equal("false", cut.Find(".desktop-sidebar-toggle-btn").GetAttribute("aria-expanded"));
        Assert.Equal("false", cut.Find(".mobile-drawer-toggle-btn").GetAttribute("aria-expanded"));

        // Mobile drawer toggle does NOT mutate desktop collapsed state
        cut.Find(".mobile-drawer-toggle-btn").Click();
        Assert.Contains("mobile-drawer-open", cut.Find(".dashboard-shell").ClassList);
        Assert.Contains("sidebar-collapsed", cut.Find(".dashboard-shell").ClassList);
        Assert.Equal("true", cut.Find(".mobile-drawer-toggle-btn").GetAttribute("aria-expanded"));

        // Close via mobile close button
        cut.Find(".mobile-drawer-close").Click();
        Assert.DoesNotContain("mobile-drawer-open", cut.Find(".dashboard-shell").ClassList);
        Assert.Equal("false", cut.Find(".mobile-drawer-toggle-btn").GetAttribute("aria-expanded"));
    }

    [Fact]
    public void MainLayout_MobileDrawer_ClosesOnBackdropClickAndEscapeAndNavigation()
    {
        RegisterLayoutServices();

        var cut = Render<CascadingAuthenticationState>(p =>
            p.AddChildContent<MainLayout>());

        Assert.DoesNotContain("mobile-drawer-open", cut.Find(".dashboard-shell").ClassList);

        // Open via mobile toggle -> close via backdrop
        cut.Find(".mobile-drawer-toggle-btn").Click();
        Assert.Contains("mobile-drawer-open", cut.Find(".dashboard-shell").ClassList);
        cut.Find(".sidebar-backdrop").Click();
        Assert.DoesNotContain("mobile-drawer-open", cut.Find(".dashboard-shell").ClassList);

        // Open again -> close via Escape key
        cut.Find(".mobile-drawer-toggle-btn").Click();
        Assert.Contains("mobile-drawer-open", cut.Find(".dashboard-shell").ClassList);
        cut.Find(".dashboard-shell").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.DoesNotContain("mobile-drawer-open", cut.Find(".dashboard-shell").ClassList);

        // Open again -> close on navigation
        cut.Find(".mobile-drawer-toggle-btn").Click();
        Assert.Contains("mobile-drawer-open", cut.Find(".dashboard-shell").ClassList);
        var nav = Services.GetRequiredService<NavigationManager>();
        cut.InvokeAsync(() => nav.NavigateTo("/private"));
        Assert.DoesNotContain("mobile-drawer-open", cut.Find(".dashboard-shell").ClassList);
    }

    [Fact]
    public void MainLayout_SuspendsThemeService_WhenNavigatingToMiniAppRoute()
    {
        var themeService = RegisterLayoutServices();

        var cut = Render<CascadingAuthenticationState>(p =>
            p.AddChildContent<MainLayout>());

        var nav = Services.GetRequiredService<NavigationManager>();
        cut.InvokeAsync(() => nav.NavigateTo("/tools/token-generator"));

        Assert.Equal(1, themeService.SuspendCalls);
    }

    [Fact]
    public void NavMenu_MiniAppLink_OpensInNewTab()
    {
        var cut = Render<NavMenu>();

        var link = cut.Find("a[href='tools/token-generator']");
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Equal("noopener noreferrer", link.GetAttribute("rel"));
    }

    [Fact]
    public void MiniAppLayout_DoesNotApplyDashboardThemeClassesOrAttributes()
    {
        var cut = Render<MiniAppLayout>();

        var shell = cut.Find(".miniapp-shell");
        Assert.DoesNotContain("dashboard-themed", shell.ClassList);
        Assert.Null(shell.GetAttribute("data-dashboard-theme"));
    }

    [Fact]
    public void TokenGenerator_UsesMiniAppLayout()
    {
        var layoutAttr = typeof(Dashboard.Client.Pages.TokenGenerator)
            .GetCustomAttributes(typeof(LayoutAttribute), inherit: true)
            .OfType<LayoutAttribute>()
            .SingleOrDefault();

        Assert.NotNull(layoutAttr);
        Assert.Equal(typeof(MiniAppLayout), layoutAttr.LayoutType);
    }

    [Fact]
    public void HomeAndPrivateDashboard_MiniAppLinks_OpenInNewTab()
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

        var homeCut = Render<Dashboard.Client.Pages.Home>();
        var homeLink = homeCut.Find("a[href='tools/token-generator']");
        Assert.Equal("_blank", homeLink.GetAttribute("target"));
        Assert.Equal("noopener noreferrer", homeLink.GetAttribute("rel"));

        var privateCut = Render<Dashboard.Client.Pages.PrivateDashboard>();
        var privateLink = privateCut.Find("a[href='tools/token-generator']");
        Assert.Equal("_blank", privateLink.GetAttribute("target"));
        Assert.Equal("noopener noreferrer", privateLink.GetAttribute("rel"));
    }
}
