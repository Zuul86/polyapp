using Bunit;
using Dashboard.Client.Services;
using Microsoft.JSInterop;
using Xunit;

namespace Dashboard.Tests.Client;

public sealed class ThemeServiceTests : BunitContext
{
    [Fact]
    public void Themes_ContainsFourDistinctThemes_WithMidnightAsDefault()
    {
        var service = new ThemeService(JSInterop.JSRuntime);

        Assert.Equal(4, service.Themes.Count);
        Assert.Equal(
            ["midnight", "paper", "terminal", "brutalist"],
            service.Themes.Select(t => t.Id).ToArray());
        Assert.Equal(
            ["dark", "light", "dark", "light"],
            service.Themes.Select(t => t.ColorScheme).ToArray());
        Assert.Equal("midnight", service.CurrentTheme.Id);
        Assert.All(service.Themes, t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
            Assert.NotEmpty(t.PreviewSwatches);
        });
    }

    [Fact]
    public async Task InitializeAsync_AppliesStoredTheme_AndRaisesThemeChanged()
    {
        var moduleInterop = JSInterop.SetupModule("./js/themeInterop.js");
        moduleInterop.Setup<string>("initTheme", _ => true).SetResult("paper");
        moduleInterop.SetupVoid("applyTheme", "paper", "light", ThemeService.StorageKey).SetVoidResult();
        moduleInterop.SetupVoid("dispose").SetVoidResult();

        await using var service = new ThemeService(JSInterop.JSRuntime);
        var changeCount = 0;
        service.ThemeChanged += () => changeCount++;

        await service.InitializeAsync();
        await service.InitializeAsync(); // Idempotent second call

        Assert.Equal("paper", service.CurrentTheme.Id);
        Assert.Equal("light", service.CurrentTheme.ColorScheme);
        Assert.Equal(1, changeCount);
        moduleInterop.VerifyInvoke("initTheme", calledTimes: 1);
        moduleInterop.VerifyInvoke("applyTheme", calledTimes: 1);
    }

    [Fact]
    public async Task InitializeAsync_FallsBackToMidnight_WhenStoredThemeIsUnknown()
    {
        var moduleInterop = JSInterop.SetupModule("./js/themeInterop.js");
        moduleInterop.Setup<string>("initTheme", _ => true).SetResult("corrupted-value");
        moduleInterop.SetupVoid("applyTheme", "midnight", "dark", ThemeService.StorageKey).SetVoidResult();
        moduleInterop.SetupVoid("dispose").SetVoidResult();

        await using var service = new ThemeService(JSInterop.JSRuntime);

        await service.InitializeAsync();

        Assert.Equal("midnight", service.CurrentTheme.Id);
        moduleInterop.VerifyInvoke("applyTheme", calledTimes: 1);
    }

    [Fact]
    public async Task SetThemeAsync_UpdatesCurrentTheme_InvokesJs_AndFiresEvent()
    {
        var moduleInterop = JSInterop.SetupModule("./js/themeInterop.js");
        moduleInterop.SetupVoid("applyTheme", "brutalist", "light", ThemeService.StorageKey).SetVoidResult();
        moduleInterop.SetupVoid("dispose").SetVoidResult();

        await using var service = new ThemeService(JSInterop.JSRuntime);
        var changeCount = 0;
        service.ThemeChanged += () => changeCount++;

        await service.SetThemeAsync("brutalist");
        await service.SetThemeAsync("unknown-theme");

        Assert.Equal("brutalist", service.CurrentTheme.Id);
        Assert.Equal(1, changeCount);
        moduleInterop.VerifyInvoke("applyTheme", calledTimes: 1);
    }

    [Fact]
    public async Task SetThemeAsync_StillUpdatesInMemoryState_WhenJsThrows()
    {
        var moduleInterop = JSInterop.SetupModule("./js/themeInterop.js");
        moduleInterop.SetupVoid("applyTheme", _ => true)
            .SetException(new JSException("localStorage blocked"));
        moduleInterop.SetupVoid("dispose").SetVoidResult();

        await using var service = new ThemeService(JSInterop.JSRuntime);
        var changeCount = 0;
        service.ThemeChanged += () => changeCount++;

        var ex = await Record.ExceptionAsync(() => service.SetThemeAsync("terminal").AsTask());

        Assert.Null(ex);
        Assert.Equal("terminal", service.CurrentTheme.Id);
        Assert.Equal(1, changeCount);
    }

    [Fact]
    public void OnExternalThemeChanged_UpdatesThemeForValidId_AndIgnoresUnknownId()
    {
        var service = new ThemeService(JSInterop.JSRuntime);
        var changeCount = 0;
        service.ThemeChanged += () => changeCount++;

        service.OnExternalThemeChanged("terminal");
        Assert.Equal("terminal", service.CurrentTheme.Id);
        Assert.Equal(1, changeCount);

        service.OnExternalThemeChanged("nope");
        Assert.Equal("terminal", service.CurrentTheme.Id);
        Assert.Equal(1, changeCount);
    }

    [Fact]
    public async Task DisposeAsync_SwallowsJSDisconnectedException()
    {
        var moduleInterop = JSInterop.SetupModule("./js/themeInterop.js");
        moduleInterop.SetupVoid("applyTheme", _ => true).SetVoidResult();
        moduleInterop.SetupVoid("dispose").SetException(new JSDisconnectedException("Circuit disconnected"));

        var service = new ThemeService(JSInterop.JSRuntime);
        await service.SetThemeAsync("paper");

        var exception = await Record.ExceptionAsync(() => service.DisposeAsync().AsTask());
        Assert.Null(exception);
    }

    [Fact]
    public async Task SuspendForMiniAppAsync_InvokesEnterMiniAppMode_AndAllowsReinitialization()
    {
        var moduleInterop = JSInterop.SetupModule("./js/themeInterop.js");
        moduleInterop.Setup<string>("initTheme", _ => true).SetResult("brutalist");
        moduleInterop.SetupVoid("applyTheme", "brutalist", "light", ThemeService.StorageKey).SetVoidResult();
        moduleInterop.SetupVoid("enterMiniAppMode").SetVoidResult();
        moduleInterop.SetupVoid("dispose").SetVoidResult();

        await using var service = new ThemeService(JSInterop.JSRuntime);

        await service.InitializeAsync();
        await service.SuspendForMiniAppAsync();
        await service.InitializeAsync();

        moduleInterop.VerifyInvoke("enterMiniAppMode", calledTimes: 1);
        moduleInterop.VerifyInvoke("initTheme", calledTimes: 2);
        moduleInterop.VerifyInvoke("applyTheme", calledTimes: 2);
    }
}
