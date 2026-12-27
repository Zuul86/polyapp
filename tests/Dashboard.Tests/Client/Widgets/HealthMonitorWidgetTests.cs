using Bunit;
using Dashboard.Client.Components.Widgets;
using Dashboard.Client.Services;
using Dashboard.Shared.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dashboard.Tests.Client.Widgets;

public sealed class HealthMonitorWidgetTests : BunitContext
{
    private StubHttpMessageHandler RegisterHealthHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn)
    {
        var handler = new StubHttpMessageHandler(fn);
        Services.AddSingleton(new DashboardApiClient(new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:7071/")
        }));
        return handler;
    }

    [Fact]
    public void RendersHealthyBannerAndMetrics_WhenBackendOnline()
    {
        RegisterHealthHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new HealthStatusDto
        {
            Status = "Healthy",
            Service = "Dashboard.Api",
            Framework = ".NET 10.0.16",
            StorageMode = "InMemoryFallback",
            UptimeSeconds = 42
        })));

        var cut = Render<HealthMonitorWidget>();

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(".health-status-banner.healthy"));
            Assert.Contains("Healthy", cut.Markup);
            Assert.Contains("Connected to Dashboard.Api", cut.Markup);
            Assert.Contains("InMemoryFallback", cut.Markup);
            Assert.Contains("42s", cut.Markup);
        });
    }

    [Fact]
    public void RendersDegradedBanner_WhenBackendOffline()
    {
        RegisterHealthHandler((_, _) => throw new HttpRequestException("Connection refused"));

        var cut = Render<HealthMonitorWidget>();

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(".health-status-banner.degraded"));
            Assert.Contains("Unreachable", cut.Markup);
            Assert.Contains("Connection refused", cut.Markup);
            Assert.Contains("Offline", cut.Markup);
        });
    }

    [Fact]
    public void RefreshButton_ReprobesHealthEndpoint()
    {
        var handler = RegisterHealthHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new HealthStatusDto
        {
            Status = "Healthy",
            Service = "Dashboard.Api",
            UptimeSeconds = 10
        })));

        var cut = Render<HealthMonitorWidget>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));

        cut.Find("button.btn-outline-secondary").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
    }

    [Fact]
    public void Dispose_CancelsPeriodicTimerCleanly()
    {
        RegisterHealthHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new HealthStatusDto())));

        var cut = Render<HealthMonitorWidget>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".health-status-banner.healthy")));

        var exception = Record.Exception(Dispose);
        Assert.Null(exception);
    }

    [Fact]
    public void RendersStaticModeBanner_AndSkipsHttpRequests_WhenStaticOnlyModeEnabled()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("HTTP must not be called in static mode"));
        Services.AddSingleton(new DashboardApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7071/") },
            localStore: null,
            options: new DashboardClientOptions { StaticOnlyMode = true }));

        var cut = Render<HealthMonitorWidget>();

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(".health-status-banner.static-mode"));
            Assert.Contains("Static Mode", cut.Markup);
            Assert.Contains("Browser localStorage", cut.Markup);
            Assert.DoesNotContain("Unreachable", cut.Markup);
            Assert.Empty(handler.Requests);
        });
    }
}
