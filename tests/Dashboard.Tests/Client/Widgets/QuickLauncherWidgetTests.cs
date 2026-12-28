using System.Net;
using System.Text.Json;
using Bunit;
using Dashboard.Client.Components.Widgets;
using Dashboard.Client.Services;
using Dashboard.Shared.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dashboard.Tests.Client.Widgets;

public sealed class QuickLauncherWidgetTests : BunitContext
{
    private static readonly WidgetConfigDto[] SampleWidgets =
    [
        new WidgetConfigDto
        {
            Id = "widget-token-gen",
            Title = "3D Token Generator",
            Description = "Parametric coin designer",
            Url = "/tools/token-generator",
            Category = "Mini-App",
            IsPrivate = false,
            IsInternal = true,
            SortOrder = 1
        },
        new WidgetConfigDto
        {
            Id = "widget-github",
            Title = "MiniAppHub Repo",
            Description = "GitHub repository",
            Url = "https://github.com/Zuul86/polyapp",
            Category = "DevOps",
            IsPrivate = false,
            IsInternal = false,
            SortOrder = 2
        },
        new WidgetConfigDto
        {
            Id = "widget-ha",
            Title = "Home Assistant",
            Description = "Private smart-home hub",
            Url = "http://homeassistant.local:8123",
            Category = "Self-Hosted",
            IsPrivate = true,
            IsInternal = false,
            SortOrder = 10
        }
    ];

    private StubHttpMessageHandler RegisterApiClient(List<WidgetConfigDto> store, bool authorizeWrites = true)
    {
        var auth = this.AddAuthorization();
        if (authorizeWrites)
        {
            auth.SetAuthorized("dev@localhost");
            auth.SetRoles(Dashboard.Client.Auth.GoogleAuthOptions.AllowedUserRole);
            auth.SetPolicies(Dashboard.Client.Auth.GoogleAuthOptions.AllowedUserPolicy);
        }
        else
        {
            auth.SetNotAuthorized();
        }

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                return Task.FromResult(StubHttpMessageHandler.JsonResponse(store));
            }

            if (req.Method == HttpMethod.Post)
            {
                var body = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "{}";
                var created = JsonSerializer.Deserialize<WidgetConfigDto>(body)!;
                store.Add(created);
                return Task.FromResult(StubHttpMessageHandler.JsonResponse(created));
            }

            if (req.Method == HttpMethod.Delete)
            {
                var id = Uri.UnescapeDataString(req.RequestUri!.Segments[^1]);
                store.RemoveAll(w => w.Id == id);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        Services.AddSingleton(new DashboardApiClient(new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:7071/")
        }));

        return handler;
    }

    [Fact]
    public void RendersOnlyPublicTiles_AndHidesPrivateCheckbox_WhenIncludePrivateIsFalse()
    {
        RegisterApiClient([.. SampleWidgets]);

        var cut = Render<QuickLauncherWidget>(p => p.Add(w => w.IncludePrivate, false));

        cut.WaitForAssertion(() =>
        {
            var tiles = cut.FindAll(".launcher-tile");
            Assert.Equal(2, tiles.Count);
            Assert.Contains("3D Token Generator", cut.Markup);
            Assert.DoesNotContain("Home Assistant", cut.Markup);
        });

        cut.Find("button.btn-outline-info").Click();

        Assert.NotNull(cut.Find(".add-tile-form"));
        Assert.Empty(cut.FindAll(".private-checkbox-label"));
    }

    [Fact]
    public void FiltersTiles_WhenSearchInputChanges()
    {
        RegisterApiClient([.. SampleWidgets]);

        var cut = Render<QuickLauncherWidget>(p => p.Add(w => w.IncludePrivate, false));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".launcher-tile").Count));

        cut.Find("input[type='search']").Input("Token");

        var tiles = cut.FindAll(".launcher-tile");
        Assert.Single(tiles);
        Assert.Contains("3D Token Generator", tiles[0].TextContent);
    }

    [Fact]
    public void SavesNewTile_AndRefreshesGrid_WhenFormSubmitted()
    {
        var store = new List<WidgetConfigDto>(SampleWidgets);
        var handler = RegisterApiClient(store);

        var cut = Render<QuickLauncherWidget>(p => p.Add(w => w.IncludePrivate, false));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".launcher-tile").Count));

        cut.Find("button.btn-outline-info").Click();
        cut.Find("input[placeholder='Title (e.g. OctoPrint)']").Change("Custom Tool");
        cut.Find("input[placeholder='URL (https://...)']").Change("/tools/custom");
        cut.Find("input[placeholder='Short description']").Change("Internal tool");
        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Custom Tool", cut.Markup);
            Assert.Empty(cut.FindAll(".add-tile-form"));
        });

        var postReq = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Post);
        var posted = JsonSerializer.Deserialize<WidgetConfigDto>(postReq.Body!);
        Assert.NotNull(posted);
        Assert.Equal("Custom Tool", posted.Title);
        Assert.False(posted.IsPrivate);
        Assert.True(posted.IsInternal);
    }

    [Fact]
    public void ShowsPrivateBadgeAndCheckbox_WhenIncludePrivateIsTrue()
    {
        RegisterApiClient([.. SampleWidgets]);

        var cut = Render<QuickLauncherWidget>(p => p.Add(w => w.IncludePrivate, true));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(3, cut.FindAll(".launcher-tile").Count);
            Assert.Single(cut.FindAll(".tile-lock-badge"));
            Assert.Contains("Home Assistant", cut.Markup);
        });

        cut.Find("button.btn-outline-info").Click();
        Assert.Single(cut.FindAll(".private-checkbox-label"));
    }

    [Fact]
    public void DeletesTile_WhenRemoveButtonClicked()
    {
        var store = new List<WidgetConfigDto>(SampleWidgets);
        var handler = RegisterApiClient(store);

        var cut = Render<QuickLauncherWidget>(p => p.Add(w => w.IncludePrivate, false));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".launcher-tile").Count));

        cut.FindAll(".tile-delete-btn")[0].Click();

        cut.WaitForAssertion(() =>
        {
            var deleteReq = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Delete);
            Assert.Equal("/api/items/widgets/widget-token-gen", deleteReq.RequestUri?.AbsolutePath);
            Assert.DoesNotContain("3D Token Generator", cut.Markup);
        });
    }

    [Fact]
    public void LauncherTiles_OpenInternalMiniAppsAndExternalLinksInNewTab()
    {
        RegisterApiClient([.. SampleWidgets]);

        var cut = Render<QuickLauncherWidget>(p => p.Add(w => w.IncludePrivate, false));

        cut.WaitForAssertion(() =>
        {
            var links = cut.FindAll("a.tile-body-link");
            Assert.Equal(2, links.Count);
            Assert.All(links, link =>
            {
                Assert.Equal("_blank", link.GetAttribute("target"));
                Assert.Equal("noopener noreferrer", link.GetAttribute("rel"));
            });
        });
    }

    [Fact]
    public void HidesAddAndDeleteControls_WhenUserIsNotAuthorized()
    {
        RegisterApiClient([.. SampleWidgets], authorizeWrites: false);

        var cut = Render<QuickLauncherWidget>(p => p.Add(w => w.IncludePrivate, false));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, cut.FindAll(".launcher-tile").Count);
            Assert.Empty(cut.FindAll("button.btn-outline-info"));
            Assert.Empty(cut.FindAll(".tile-delete-btn"));
        });
    }
}
