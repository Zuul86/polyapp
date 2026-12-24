using Bunit;
using Dashboard.Client.Services;
using Dashboard.Shared.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Xunit;

namespace Dashboard.Tests.Client;

public sealed class TokenGeneratorJsInteropTests : BunitContext
{
    [Fact]
    public async Task InitializeAndUpdate_ImportModuleAndInvokeExpectedJsFunctions()
    {
        var moduleInterop = JSInterop.SetupModule("./js/tokenGeneratorInterop.js");
        moduleInterop.Setup<TokenMeshStats>("initScene", _ => true)
            .SetResult(new TokenMeshStats { TriangleCount = 1200, RebuildDurationMs = 45, HalfThicknessMm = 2.0, HasUsablePins = true });
        moduleInterop.Setup<TokenMeshStats>("updateToken", _ => true)
            .SetResult(new TokenMeshStats { TriangleCount = 1450, RebuildDurationMs = 30, HalfThicknessMm = 2.0, HasUsablePins = true });
        moduleInterop.SetupVoid("dispose").SetVoidResult();

        await using var interop = new TokenGeneratorJsInterop(JSInterop.JSRuntime);
        var preset = new TokenPresetDto { Name = "Test Coin" };

        var initStats = await interop.InitializeAsync(default(ElementReference), preset, "plate");
        var updateStats = await interop.UpdateTokenAsync(preset, "assembled");

        Assert.Equal(1200, initStats.TriangleCount);
        Assert.Equal(1450, updateStats.TriangleCount);
        moduleInterop.VerifyInvoke("initScene");
        moduleInterop.VerifyInvoke("updateToken");
    }

    [Fact]
    public async Task CameraExportAndNormalize_ForwardArgumentsToModule()
    {
        var moduleInterop = JSInterop.SetupModule("./js/tokenGeneratorInterop.js");
        moduleInterop.SetupVoid("setCameraView", "front").SetVoidResult();
        moduleInterop.SetupVoid("exportStl", "plate", "coin-plate.stl").SetVoidResult();
        moduleInterop.SetupVoid("export3Mf", "plate", "coin-plate.3mf").SetVoidResult();
        moduleInterop.Setup<string>("normalizeRasterImage", "data:image/png;base64,AAA", 256)
            .SetResult("data:image/png;base64,BBB");
        moduleInterop.SetupVoid("dispose").SetVoidResult();

        await using var interop = new TokenGeneratorJsInterop(JSInterop.JSRuntime);

        await interop.SetCameraViewAsync("front");
        await interop.ExportStlAsync("plate", "coin-plate.stl");
        await interop.Export3MfAsync("plate", "coin-plate.3mf");
        var normalized = await interop.NormalizeRasterDataUriAsync("data:image/png;base64,AAA", 256);

        Assert.Equal("data:image/png;base64,BBB", normalized);
        moduleInterop.VerifyInvoke("setCameraView");
        moduleInterop.VerifyInvoke("exportStl");
        moduleInterop.VerifyInvoke("export3Mf");
        moduleInterop.VerifyInvoke("normalizeRasterImage");
    }

    [Fact]
    public async Task DisposeAsync_SwallowsJSDisconnectedException()
    {
        var moduleInterop = JSInterop.SetupModule("./js/tokenGeneratorInterop.js");
        moduleInterop.SetupVoid("setCameraView", _ => true).SetVoidResult();
        moduleInterop.SetupVoid("dispose").SetException(new JSDisconnectedException("Circuit disconnected"));

        var interop = new TokenGeneratorJsInterop(JSInterop.JSRuntime);
        await interop.SetCameraViewAsync("iso");

        var exception = await Record.ExceptionAsync(() => interop.DisposeAsync().AsTask());
        Assert.Null(exception);
    }

    private sealed class FailingImportJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromException<TValue>(new JSException("Failed to fetch dynamically imported module"));

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromException<TValue>(new JSException("Failed to fetch dynamically imported module"));
    }

    [Fact]
    public async Task DisposeAsync_SwallowsFaultedModuleImportJSException()
    {
        var interop = new TokenGeneratorJsInterop(new FailingImportJsRuntime());

        await Assert.ThrowsAsync<JSException>(() => interop.SetCameraViewAsync("iso").AsTask());

        var disposeException = await Record.ExceptionAsync(() => interop.DisposeAsync().AsTask());
        Assert.Null(disposeException);
    }
}
