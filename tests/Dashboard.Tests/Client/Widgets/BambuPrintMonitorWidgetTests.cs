using System.Text.Json;
using Bunit;
using Dashboard.Client.Components.Widgets;
using Dashboard.Client.Services;
using Dashboard.Shared.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dashboard.Tests.Client.Widgets;

public sealed class BambuPrintMonitorWidgetTests : BunitContext
{
    private static PrintMonitorFeedDto CreateFeed(int progress = 68, string state = "Printing") =>
        new()
        {
            Current = new PrintStatusDto
            {
                Id = "print-latest",
                PrinterName = "Bambu Lab A1",
                State = state,
                JobName = "Dual_Split_Token_40mm_PLA.3mf",
                ProgressPercent = progress,
                CurrentLayer = 14,
                TotalLayers = 20,
                RemainingMinutes = 11,
                NozzleTempCelsius = 220.0,
                BedTempCelsius = 60.0,
                FilamentSlots =
                [
                    new FilamentSlotDto { SlotIndex = 1, Material = "PLA Basic", ColorHex = "#00AE42", IsActive = true },
                    new FilamentSlotDto { SlotIndex = 2, Material = "PLA Matte", ColorHex = "#1E293B", IsActive = false },
                    new FilamentSlotDto { SlotIndex = 3, Material = "PETG HF", ColorHex = "#38BDF8", IsActive = false },
                    new FilamentSlotDto { SlotIndex = 4, Material = "PLA Silk", ColorHex = "#F59E0B", IsActive = false }
                ]
            },
            RecentJobs =
            [
                new PrintStatusDto
                {
                    Id = "job-history-01",
                    State = "Finished",
                    JobName = "Alignment_Pins_Test_v2.3mf",
                    ProgressPercent = 100,
                    CurrentLayer = 12,
                    TotalLayers = 12
                }
            ]
        };

    private void AuthorizeUser(bool allowed = true)
    {
        var auth = this.AddAuthorization();
        if (allowed)
        {
            auth.SetAuthorized("dev@localhost");
            auth.SetRoles(Dashboard.Client.Auth.GoogleAuthOptions.AllowedUserRole);
            auth.SetPolicies(Dashboard.Client.Auth.GoogleAuthOptions.AllowedUserPolicy);
        }
        else
        {
            auth.SetAuthorized("guest@example.com");
            auth.SetRoles("viewer");
        }
    }

    [Fact]
    public void RendersActivePrintJobTempsAmsSlotsAndRecentJobs()
    {
        AuthorizeUser();
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(CreateFeed())));

        Services.AddSingleton(new DashboardApiClient(new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:7071/")
        }));

        var cut = Render<BambuPrintMonitorWidget>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Bambu Lab A1", cut.Markup);
            Assert.Contains("Dual_Split_Token_40mm_PLA.3mf", cut.Markup);
            Assert.Contains("68%", cut.Markup);
            Assert.Contains("220°C", cut.Markup);
            Assert.Contains("60°C", cut.Markup);
            Assert.Equal(4, cut.FindAll(".ams-slot").Count);
            Assert.Contains("A1", cut.Markup);
            Assert.Contains("A4", cut.Markup);
            Assert.Single(cut.FindAll(".bambu-history-item"));
            Assert.Contains("Alignment_Pins_Test_v2.3mf", cut.Markup);
        });
    }

    [Fact]
    public void SimulateMqttPush_PostsStatusAndReloadsFeed()
    {
        AuthorizeUser();
        var currentFeed = CreateFeed(progress: 68);
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Post)
            {
                var body = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "{}";
                var posted = JsonSerializer.Deserialize<PrintStatusDto>(body)!;
                currentFeed = currentFeed with { Current = posted };
                return Task.FromResult(StubHttpMessageHandler.JsonResponse(posted));
            }

            return Task.FromResult(StubHttpMessageHandler.JsonResponse(currentFeed));
        });

        Services.AddSingleton(new DashboardApiClient(new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:7071/")
        }));

        var cut = Render<BambuPrintMonitorWidget>();
        cut.WaitForAssertion(() => Assert.Contains("68%", cut.Markup));

        cut.Find("button.btn-outline-info").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("90%", cut.Markup);
            Assert.Equal(3, handler.Requests.Count);
            Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
            Assert.Equal(HttpMethod.Post, handler.Requests[1].Method);
            Assert.Equal("/api/print-status", handler.Requests[1].RequestUri?.AbsolutePath);
            Assert.Equal(HttpMethod.Get, handler.Requests[2].Method);
        });
    }

    [Fact]
    public void SimulateMqttPush_UpdatesFeedLocally_WhenApiOffline()
    {
        AuthorizeUser();
        var handler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("Offline"));
        Services.AddSingleton(new DashboardApiClient(new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:7071/")
        }));

        var cut = Render<BambuPrintMonitorWidget>();
        cut.WaitForAssertion(() => Assert.Contains("68%", cut.Markup));

        cut.Find("button.btn-outline-info").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("90%", cut.Markup);
            Assert.Contains("Dual_Split_Token_40mm_PLA.3mf", cut.Markup);
        });
    }

    [Fact]
    public void SimulateMqttPush_ShowsInlineErrorAndPreservesStep_WhenBackendReturns401()
    {
        AuthorizeUser();
        var currentFeed = CreateFeed(progress: 68);
        var postAttempt = 0;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Post)
            {
                postAttempt++;
                if (postAttempt == 1)
                {
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
                }

                var body = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "{}";
                var posted = JsonSerializer.Deserialize<PrintStatusDto>(body)!;
                currentFeed = currentFeed with { Current = posted };
                return Task.FromResult(StubHttpMessageHandler.JsonResponse(posted));
            }

            return Task.FromResult(StubHttpMessageHandler.JsonResponse(currentFeed));
        });

        Services.AddSingleton(new DashboardApiClient(new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:7071/")
        }));

        var cut = Render<BambuPrintMonitorWidget>();
        cut.WaitForAssertion(() => Assert.Contains("68%", cut.Markup));

        // First push fails with 401 -> shows error, does not advance step
        cut.Find("button.btn-outline-info").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Failed to push simulated status", cut.Markup);
            Assert.Contains("68%", cut.Markup);
        });

        // Second push succeeds -> still executes step 1 (90%) and clears error
        cut.Find("button.btn-outline-info").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("90%", cut.Markup);
            Assert.DoesNotContain("Failed to push simulated status", cut.Markup);
        });
    }

    [Fact]
    public void HidesSimulateMqttPushButton_WhenUserIsNotInAllowedUserRole()
    {
        AuthorizeUser(allowed: false);
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(CreateFeed())));

        Services.AddSingleton(new DashboardApiClient(new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:7071/")
        }));

        var cut = Render<BambuPrintMonitorWidget>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Bambu Lab A1", cut.Markup);
            Assert.Empty(cut.FindAll("button.btn-outline-info"));
        });
    }
}
