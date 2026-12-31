using System.Net;
using System.Text.Json;
using Bunit;
using Dashboard.Client.Pages;
using Dashboard.Client.Services;
using Dashboard.Shared.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dashboard.Tests.Client.Pages;

public sealed class TokenGeneratorTests : BunitContext
{
    private sealed class FakeTokenGeneratorJsInterop : ITokenGeneratorJsInterop
    {
        public List<(TokenPresetDto Preset, string ViewMode)> InitializeCalls { get; } = [];
        public List<(TokenPresetDto Preset, string ViewMode)> UpdateCalls { get; } = [];
        public List<string> CameraViews { get; } = [];
        public List<(string Target, string FileName)> ExportCalls { get; } = [];
        public List<(string Target, string FileName)> Export3MfCalls { get; } = [];
        public List<(string DataUri, int MaxSize)> NormalizedImages { get; } = [];
        public bool Disposed { get; private set; }

        public ValueTask<TokenMeshStats> InitializeAsync(
            ElementReference canvasContainer,
            TokenPresetDto initialPreset,
            string viewMode,
            CancellationToken cancellationToken = default)
        {
            InitializeCalls.Add((initialPreset, viewMode));
            return ValueTask.FromResult(BuildStats(initialPreset));
        }

        public ValueTask<TokenMeshStats> UpdateTokenAsync(
            TokenPresetDto preset,
            string viewMode,
            CancellationToken cancellationToken = default)
        {
            UpdateCalls.Add((preset, viewMode));
            return ValueTask.FromResult(BuildStats(preset));
        }

        public ValueTask SetCameraViewAsync(string presetView, CancellationToken cancellationToken = default)
        {
            CameraViews.Add(presetView);
            return ValueTask.CompletedTask;
        }

        public ValueTask ExportStlAsync(string exportTarget, string fileName, CancellationToken cancellationToken = default)
        {
            ExportCalls.Add((exportTarget, fileName));
            return ValueTask.CompletedTask;
        }

        public ValueTask Export3MfAsync(string exportTarget, string fileName, CancellationToken cancellationToken = default)
        {
            Export3MfCalls.Add((exportTarget, fileName));
            return ValueTask.CompletedTask;
        }

        public ValueTask<string> NormalizeRasterDataUriAsync(string dataUri, int maxSize, CancellationToken cancellationToken = default)
        {
            NormalizedImages.Add((dataUri, maxSize));
            return ValueTask.FromResult("data:image/png;base64,NORMALIZED");
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        private static TokenMeshStats BuildStats(TokenPresetDto preset)
        {
            var safety = TokenPresetValidator.Evaluate(preset);
            return new TokenMeshStats
            {
                TriangleCount = 2400,
                RebuildDurationMs = 35,
                HalfThicknessMm = safety.HalfBaseHeightMm,
                EffectiveSocketDepthMm = safety.EffectiveSocketDepthMm,
                EffectivePegHeightMm = safety.EffectivePegHeightMm,
                HasUsablePins = safety.HasUsablePins,
                WarningMessage = safety.WarningMessage
            };
        }
    }

    private (StubHttpMessageHandler Handler, FakeTokenGeneratorJsInterop Js) RegisterServices(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> httpHandler,
        bool authorizeWrites = true)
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

        var stub = new StubHttpMessageHandler(httpHandler);
        var js = new FakeTokenGeneratorJsInterop();
        Services.AddSingleton(new DashboardApiClient(new HttpClient(stub)
        {
            BaseAddress = new Uri("http://localhost:7071/")
        }));
        Services.AddSingleton<ITokenGeneratorJsInterop>(js);
        return (stub, js);
    }

    [Fact]
    public void InitialRender_LoadsPresetsFromApiAndInitializesViewport()
    {
        var apiPreset = new TokenPresetDto
        {
            Id = "preset-nwr",
            Name = "New World Riders 40mm",
            FrontFace = new TokenFaceReliefDto
            {
                TopRimText = "NEW WORLD",
                BottomRimText = "RIDERS",
                Enabled = true,
                BuiltInIcon = "star"
            },
            BackFace = new TokenFaceReliefDto
            {
                TopRimText = "EST 2026",
                BottomRimText = "CHAPTER ONE"
            }
        };

        var (_, js) = RegisterServices((_, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(new[] { apiPreset })));

        var cut = Render<TokenGenerator>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("New World Riders 40mm", cut.Markup);
            Assert.NotEmpty(js.InitializeCalls);
            Assert.Equal("plate", js.InitializeCalls[0].ViewMode);
            Assert.Contains("2,400 tris", cut.Markup);
        });
    }

    [Fact]
    public void InitialRender_FallsBackToDefaultPreset_WhenApiOffline()
    {
        var (_, js) = RegisterServices((_, _) => throw new HttpRequestException("Offline"));

        var cut = Render<TokenGenerator>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Default Commemorative Coin (40mm)", cut.Markup);
            Assert.NotEmpty(js.InitializeCalls);
        });
    }

    [Fact]
    public async Task IndependentFrontAndBackText_AndCopyFrontToBack_UpdatesBackFaceOnlyWhenRequested()
    {
        RegisterServices((_, _) => throw new HttpRequestException("Offline"));

        var cut = Render<TokenGenerator>();
        cut.WaitForAssertion(() => Assert.Contains("Default Commemorative Coin", cut.Markup));

        await cut.Find("button[data-tab='front']").ClickAsync(new MouseEventArgs());
        await cut.Find("input[data-field='topRimText']").InputAsync(new ChangeEventArgs { Value = "NEW WORLD" });
        await cut.Find("input[data-field='bottomRimText']").InputAsync(new ChangeEventArgs { Value = "RIDERS" });

        await cut.Find("button[data-tab='back']").ClickAsync(new MouseEventArgs());
        Assert.Equal("POLYAPP", cut.Find("input[data-field='topRimText']").GetAttribute("value"));
        Assert.Equal("2026", cut.Find("input[data-field='bottomRimText']").GetAttribute("value"));

        await cut.Find("button[data-action='copy-front-to-back']").ClickAsync(new MouseEventArgs());
        Assert.Equal("NEW WORLD", cut.Find("input[data-field='topRimText']").GetAttribute("value"));
        Assert.Equal("RIDERS", cut.Find("input[data-field='bottomRimText']").GetAttribute("value"));
    }

    [Fact]
    public async Task MatchRimHeightButton_SyncsTextAndArtworkDepthToRimRelief()
    {
        RegisterServices((_, _) => throw new HttpRequestException("Offline"));

        var cut = Render<TokenGenerator>();
        cut.WaitForAssertion(() => Assert.Contains("Default Commemorative Coin", cut.Markup));

        await cut.Find("input[data-field='rimReliefMm']").InputAsync(new ChangeEventArgs { Value = "1.2" });
        await cut.Find("button[data-tab='front']").ClickAsync(new MouseEventArgs());
        await cut.Find("button[data-action='match-rim-height']").ClickAsync(new MouseEventArgs());

        Assert.Equal("1.2", cut.Find("input[data-field='textDepthMm']").GetAttribute("value"));
        Assert.Equal("1.2", cut.Find("input[data-field='artworkDepthMm']").GetAttribute("value"));
    }

    [Fact]
    public void SocketSafetyWarning_DisplaysWhenEngravingCollidesWithPins()
    {
        RegisterServices((_, _) => throw new HttpRequestException("Offline"));

        var cut = Render<TokenGenerator>();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".token-safety-warning")));

        cut.Find("input[data-field='thicknessMm']").Input("2.6");
        cut.Find("button[data-tab='front']").Click();
        cut.Find("input[data-field='textDepthMm']").Input("-0.8");

        cut.WaitForAssertion(() =>
        {
            var warning = cut.Find(".token-safety-warning");
            Assert.Contains("pins omitted", warning.TextContent, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void OversizedSvgUpload_ShowsErrorBannerWithoutMutatingPreset()
    {
        RegisterServices((_, _) => throw new HttpRequestException("Offline"));

        var cut = Render<TokenGenerator>();
        cut.WaitForAssertion(() => Assert.Contains("Default Commemorative Coin", cut.Markup));

        cut.Find("button[data-tab='front']").Click();

        var inputFile = cut.FindComponent<InputFile>();
        var oversizedBytes = new byte[TokenPresetValidator.MaxSvgBytes + 1024];
        inputFile.UploadFiles(InputFileContent.CreateFromBinary(oversizedBytes, "huge-logo.svg", contentType: "image/svg+xml"));

        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find(".token-status-banner.error");
            Assert.Contains("256 KB", banner.TextContent);
            Assert.DoesNotContain("Loaded: huge-logo.svg", cut.Markup);
        });
    }

    [Fact]
    public void SplitBodyToggle_SwitchesExportBarBetweenPlateAndCombinedToken()
    {
        var (_, js) = RegisterServices((_, _) => throw new HttpRequestException("Offline"));

        var cut = Render<TokenGenerator>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button[data-export='plate']")));

        cut.Find("button[data-export-3mf='plate']").Click();
        cut.WaitForAssertion(() =>
        {
            var export3Mf = Assert.Single(js.Export3MfCalls);
            Assert.Equal("plate", export3Mf.Target);
            Assert.EndsWith("-plate.3mf", export3Mf.FileName);
        });

        cut.Find("button[data-tab='split']").Click();
        cut.Find("input[data-field='splitEnabled']").Change(false);

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("button[data-export='plate']"));
            Assert.Single(cut.FindAll("button[data-export='combined']"));
            Assert.Single(cut.FindAll("button[data-export-3mf='combined']"));
        });

        cut.Find("button[data-export='combined']").Click();

        cut.WaitForAssertion(() =>
        {
            var export = Assert.Single(js.ExportCalls);
            Assert.Equal("combined", export.Target);
            Assert.EndsWith("-combined.stl", export.FileName);
        });
    }

    [Fact]
    public void ViewModeAndCameraButtons_InvokeJsInterop()
    {
        var (_, js) = RegisterServices((_, _) => throw new HttpRequestException("Offline"));

        var cut = Render<TokenGenerator>();
        cut.WaitForAssertion(() => Assert.NotEmpty(js.InitializeCalls));

        cut.Find("button[data-view-mode='assembled']").Click();
        cut.Find("button[data-camera='front']").Click();
        cut.Find("button[data-camera='back']").Click();
        cut.Find("button[data-camera='iso']").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains(js.UpdateCalls, c => c.ViewMode == "assembled");
            Assert.Equal(["front", "back", "iso"], js.CameraViews);
        });
    }

    [Fact]
    public void SavePreset_ShowsInlineError_WhenApiReturns401()
    {
        var (handler, _) = RegisterServices((req, _) =>
        {
            if (req.Method == HttpMethod.Post)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            return Task.FromResult(StubHttpMessageHandler.JsonResponse(new[]
            {
                DashboardApiClient.CreateDefaultTokenPreset()
            }));
        });

        var cut = Render<TokenGenerator>();
        cut.WaitForAssertion(() => Assert.Contains("Default Commemorative Coin", cut.Markup));

        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find(".token-status-banner.error");
            Assert.Contains("Failed to save preset", banner.TextContent);
            Assert.Contains(handler.Requests, r => r.Method == HttpMethod.Post && r.RequestUri?.AbsolutePath == "/api/items/tokens");
        });
    }

    [Fact]
    public void UnsupportedRasterExtension_AndMalformedSvg_AreRejectedWithInlineError()
    {
        RegisterServices((_, _) => throw new HttpRequestException("Offline"));

        var cut = Render<TokenGenerator>();
        cut.WaitForAssertion(() => Assert.Contains("Default Commemorative Coin", cut.Markup));

        cut.Find("button[data-tab='front']").Click();
        cut.FindComponent<InputFile>().UploadFiles(
            InputFileContent.CreateFromBinary([1, 2, 3, 4], "anim.gif", contentType: "image/gif"));
        cut.WaitForAssertion(() =>
            Assert.Contains("Unsupported file", cut.Find(".token-status-banner.error").TextContent));

        cut.FindComponent<InputFile>().UploadFiles(
            InputFileContent.CreateFromText("<svg><text>No paths</text></svg>", "text-only.svg", contentType: "image/svg+xml"));
        cut.WaitForAssertion(() =>
            Assert.Contains("Invalid SVG", cut.Find(".token-status-banner.error").TextContent));
    }

    [Fact]
    public void SelectingBuiltInIcon_ClearsPreviouslyUploadedArtwork()
    {
        var (_, js) = RegisterServices((_, _) => throw new HttpRequestException("Offline"));

        var cut = Render<TokenGenerator>();
        cut.WaitForAssertion(() => Assert.Contains("Default Commemorative Coin", cut.Markup));

        cut.Find("button[data-tab='front']").Click();
        var inputFile = cut.FindComponent<InputFile>();
        inputFile.UploadFiles(InputFileContent.CreateFromBinary([0x89, 0x50, 0x4E, 0x47], "logo.png", contentType: "image/png"));

        cut.WaitForAssertion(() =>
        {
            Assert.Single(js.NormalizedImages);
            Assert.Contains("logo.png", cut.Find(".upload-caption").TextContent);
        });

        cut.Find("#builtin-icon-select").Change("shield");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".upload-caption")));
    }

    [Fact]
    public void HidesSaveAndDeleteButtons_WhenUserIsNotAuthorized()
    {
        RegisterServices((_, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(new[]
            {
                DashboardApiClient.CreateDefaultTokenPreset()
            })), authorizeWrites: false);

        var cut = Render<TokenGenerator>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Default Commemorative Coin", cut.Markup);
            Assert.DoesNotContain("Save Preset", cut.Markup);
            Assert.Empty(cut.FindAll(".preset-bar-actions button.btn-outline-danger"));
        });
    }
}
