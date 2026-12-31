using Bunit;
using Dashboard.Client.Auth;
using Dashboard.Client.Pages;
using Dashboard.Client.Services;
using Dashboard.Shared.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dashboard.Tests.Client;

public sealed class TokenGeneratorUploadTests : BunitContext
{
    private const string ValidSvg = "<svg xmlns='http://www.w3.org/2000/svg'><circle r='10'/></svg>";

    private readonly FakeTokenGeneratorJsInterop _fakeJs = new();

    public TokenGeneratorUploadTests()
    {
        var auth = AddAuthorization();
        auth.SetAuthorized("user@example.com");
        auth.SetRoles(GoogleAuthOptions.AllowedUserRole);
        auth.SetPolicies(GoogleAuthOptions.AllowedUserPolicy);

        Services.AddSingleton(new DashboardApiClient(
            new HttpClient(new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("No HTTP expected")))
            {
                BaseAddress = new Uri("http://localhost:7071/")
            },
            options: new DashboardClientOptions { StaticOnlyMode = true }));

        Services.AddSingleton<ITokenGeneratorJsInterop>(_fakeJs);
    }

    [Fact]
    public void FrontFace_RendersBrowseFilesWithoutAccept_AndMediaPickerWithImageAccept()
    {
        var cut = Render<TokenGenerator>();
        cut.Find("button[data-tab='front']").Click();

        var filesLabel = cut.Find("label[data-upload-trigger='files']");
        var filesInput = cut.Find("input#artwork-files-input-front[data-upload-source='files']");
        var mediaLabel = cut.Find("label[data-upload-trigger='media']");
        var mediaInput = cut.Find("input#artwork-media-input-front[data-upload-source='media']");

        Assert.Equal("Browse Files", filesLabel.TextContent.Trim());
        Assert.Equal("artwork-files-input-front", filesLabel.GetAttribute("for"));
        Assert.Contains("visually-hidden", filesInput.ClassList);
        Assert.False(filesInput.HasAttribute("accept"));

        Assert.Equal("Media Picker", mediaLabel.TextContent.Trim());
        Assert.Equal("artwork-media-input-front", mediaLabel.GetAttribute("for"));
        Assert.Contains("visually-hidden", mediaInput.ClassList);
        Assert.Equal(TokenArtworkUploadValidator.MediaPickerAccept, mediaInput.GetAttribute("accept"));
    }

    [Fact]
    public void BrowseFiles_UploadsSvgWithOctetStreamMime_LoadsOntoFrontFace()
    {
        var cut = Render<TokenGenerator>();
        cut.Find("button[data-tab='front']").Click();

        var filesInput = FindUploadInput(cut, "files");
        filesInput.UploadFiles(InputFileContent.CreateFromText(
            ValidSvg,
            "emblem.svg",
            contentType: "application/octet-stream"));

        Assert.Contains("emblem.svg", cut.Find(".upload-caption").TextContent);
        Assert.Contains("Loaded 'emblem.svg' onto Front Face.", cut.Find(".token-status-banner.success").TextContent);

        cut.WaitForAssertion(() =>
        {
            Assert.NotNull(_fakeJs.LastUpdatedPreset);
            Assert.Equal("emblem.svg", _fakeJs.LastUpdatedPreset!.FrontFace.AssetFileName);
            Assert.StartsWith("data:image/svg+xml;base64,", _fakeJs.LastUpdatedPreset.FrontFace.AssetDataUri);
        }, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void BrowseFiles_UploadsJpgWithEmptyMime_UsesJpegDataUriForNormalization()
    {
        var cut = Render<TokenGenerator>();
        cut.Find("button[data-tab='front']").Click();

        var filesInput = FindUploadInput(cut, "files");
        filesInput.UploadFiles(InputFileContent.CreateFromBinary(
            [0xFF, 0xD8, 0xFF, 0xE0],
            "download-photo.jpg",
            contentType: ""));

        Assert.Contains("download-photo.jpg", cut.Find(".upload-caption").TextContent);
        Assert.Equal(1, _fakeJs.NormalizeCallCount);
        Assert.StartsWith("data:image/jpeg;base64,", _fakeJs.LastNormalizeInputUri);
    }

    [Fact]
    public void MediaPicker_UploadsPng_LoadsOntoFrontFace()
    {
        var cut = Render<TokenGenerator>();
        cut.Find("button[data-tab='front']").Click();

        var mediaInput = FindUploadInput(cut, "media");
        mediaInput.UploadFiles(InputFileContent.CreateFromBinary(
            [0x89, 0x50, 0x4E, 0x47],
            "library.png",
            contentType: "image/png"));

        Assert.Contains("library.png", cut.Find(".upload-caption").TextContent);
        Assert.Equal(1, _fakeJs.NormalizeCallCount);
        Assert.StartsWith("data:image/png;base64,", _fakeJs.LastNormalizeInputUri);
    }

    [Fact]
    public void BrowseFiles_UnsupportedFile_ShowsErrorWithoutOverwritingExistingArtwork()
    {
        var cut = Render<TokenGenerator>();
        cut.Find("button[data-tab='front']").Click();

        FindUploadInput(cut, "files").UploadFiles(InputFileContent.CreateFromText(
            ValidSvg,
            "emblem.svg",
            contentType: "image/svg+xml"));

        Assert.Contains("emblem.svg", cut.Find(".upload-caption").TextContent);

        FindUploadInput(cut, "files").UploadFiles(InputFileContent.CreateFromText(
            "%PDF-1.7",
            "notes.pdf",
            contentType: "application/pdf"));

        Assert.Contains("Unsupported file 'notes.pdf'", cut.Find(".token-status-banner.error").TextContent);
        Assert.Contains("emblem.svg", cut.Find(".upload-caption").TextContent);
        Assert.Equal(0, _fakeJs.NormalizeCallCount);
    }

    [Fact]
    public void ClearAndBackTab_ResetsInputAndUsesDistinctBackFaceInputIds()
    {
        var cut = Render<TokenGenerator>();
        cut.Find("button[data-tab='front']").Click();

        FindUploadInput(cut, "files").UploadFiles(InputFileContent.CreateFromText(
            ValidSvg,
            "emblem.svg",
            contentType: "image/svg+xml"));
        Assert.Contains("emblem.svg", cut.Find(".upload-caption").TextContent);

        cut.Find("button[data-action='clear-artwork']").Click();
        Assert.Empty(cut.FindAll(".upload-caption"));

        FindUploadInput(cut, "files").UploadFiles(InputFileContent.CreateFromText(
            ValidSvg,
            "emblem.svg",
            contentType: "image/svg+xml"));
        Assert.Contains("emblem.svg", cut.Find(".upload-caption").TextContent);

        cut.Find("button[data-tab='back']").Click();
        cut.Find("input[type='checkbox']").Change(true);

        var backFilesInput = cut.Find("input#artwork-files-input-back[data-upload-source='files']");
        var backMediaInput = cut.Find("input#artwork-media-input-back[data-upload-source='media']");
        Assert.False(backFilesInput.HasAttribute("accept"));
        Assert.Equal(TokenArtworkUploadValidator.MediaPickerAccept, backMediaInput.GetAttribute("accept"));
        Assert.Empty(cut.FindAll(".upload-caption"));
    }

    private static IRenderedComponent<InputFile> FindUploadInput(IRenderedComponent<TokenGenerator> cut, string source) =>
        cut.FindComponents<InputFile>()
            .Single(c => c.Find("input").GetAttribute("data-upload-source") == source);

    private sealed class FakeTokenGeneratorJsInterop : ITokenGeneratorJsInterop
    {
        public TokenPresetDto? LastUpdatedPreset { get; private set; }
        public int UpdateCount { get; private set; }
        public string? LastNormalizeInputUri { get; private set; }
        public int NormalizeCallCount { get; private set; }

        public ValueTask<TokenMeshStats> InitializeAsync(
            ElementReference canvasContainer,
            TokenPresetDto initialPreset,
            string viewMode,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new TokenMeshStats
            {
                TriangleCount = 1000,
                RebuildDurationMs = 10,
                HalfThicknessMm = 2.0,
                HasUsablePins = true
            });

        public ValueTask<TokenMeshStats> UpdateTokenAsync(
            TokenPresetDto preset,
            string viewMode,
            CancellationToken cancellationToken = default)
        {
            LastUpdatedPreset = preset;
            UpdateCount++;
            return ValueTask.FromResult(new TokenMeshStats
            {
                TriangleCount = 1100,
                RebuildDurationMs = 12,
                HalfThicknessMm = 2.0,
                HasUsablePins = true
            });
        }

        public ValueTask SetCameraViewAsync(string presetView, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask ExportStlAsync(string exportTarget, string fileName, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask Export3MfAsync(string exportTarget, string fileName, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask<string> NormalizeRasterDataUriAsync(
            string dataUri,
            int maxSize,
            CancellationToken cancellationToken = default)
        {
            LastNormalizeInputUri = dataUri;
            NormalizeCallCount++;
            return ValueTask.FromResult("data:image/png;base64,NORMALIZED");
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
