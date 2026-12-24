using Dashboard.Shared.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Dashboard.Client.Services;

public sealed class TokenGeneratorJsInterop : ITokenGeneratorJsInterop
{
    internal const string ModulePath = "./js/tokenGeneratorInterop.js";
    private readonly Lazy<Task<IJSObjectReference>> _moduleTask;

    public TokenGeneratorJsInterop(IJSRuntime jsRuntime)
    {
        _moduleTask = new Lazy<Task<IJSObjectReference>>(() =>
            jsRuntime.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask());
    }

    public async ValueTask<TokenMeshStats> InitializeAsync(
        ElementReference canvasContainer,
        TokenPresetDto initialPreset,
        string viewMode,
        CancellationToken cancellationToken = default)
    {
        var module = await _moduleTask.Value;
        return await module.InvokeAsync<TokenMeshStats>(
            "initScene",
            cancellationToken,
            canvasContainer,
            initialPreset,
            viewMode);
    }

    public async ValueTask<TokenMeshStats> UpdateTokenAsync(
        TokenPresetDto preset,
        string viewMode,
        CancellationToken cancellationToken = default)
    {
        var module = await _moduleTask.Value;
        return await module.InvokeAsync<TokenMeshStats>(
            "updateToken",
            cancellationToken,
            preset,
            viewMode);
    }

    public async ValueTask SetCameraViewAsync(string presetView, CancellationToken cancellationToken = default)
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("setCameraView", cancellationToken, presetView);
    }

    public async ValueTask ExportStlAsync(string exportTarget, string fileName, CancellationToken cancellationToken = default)
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("exportStl", cancellationToken, exportTarget, fileName);
    }

    public async ValueTask Export3MfAsync(string exportTarget, string fileName, CancellationToken cancellationToken = default)
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("export3Mf", cancellationToken, exportTarget, fileName);
    }

    public async ValueTask<string> NormalizeRasterDataUriAsync(string dataUri, int maxSize, CancellationToken cancellationToken = default)
    {
        var module = await _moduleTask.Value;
        return await module.InvokeAsync<string>("normalizeRasterImage", cancellationToken, dataUri, maxSize);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_moduleTask.IsValueCreated)
        {
            return;
        }

        try
        {
            if (_moduleTask.Value.IsFaulted || _moduleTask.Value.IsCanceled)
            {
                return;
            }

            var module = await _moduleTask.Value;
            await module.InvokeVoidAsync("dispose");
            await module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // Browser tab closed or navigated away
        }
        catch (JSException)
        {
            // Module import or JS dispose failed (e.g., offline CDN)
        }
        catch (ObjectDisposedException)
        {
        }
        catch (TaskCanceledException)
        {
        }
    }
}
