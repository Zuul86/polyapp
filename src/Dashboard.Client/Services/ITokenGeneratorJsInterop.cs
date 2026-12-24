using System.Text.Json.Serialization;
using Dashboard.Shared.Models;
using Microsoft.AspNetCore.Components;

namespace Dashboard.Client.Services;

/// <summary>
/// Mesh build metrics returned by <c>tokenGeneratorInterop.js</c> after initializing or updating the 3D scene.
/// </summary>
public sealed record TokenMeshStats
{
    [JsonPropertyName("triangleCount")]
    public int TriangleCount { get; init; }

    [JsonPropertyName("rebuildDurationMs")]
    public int RebuildDurationMs { get; init; }

    [JsonPropertyName("halfThicknessMm")]
    public double HalfThicknessMm { get; init; }

    [JsonPropertyName("effectiveSocketDepthMm")]
    public double EffectiveSocketDepthMm { get; init; }

    [JsonPropertyName("effectivePegHeightMm")]
    public double EffectivePegHeightMm { get; init; }

    [JsonPropertyName("hasUsablePins")]
    public bool HasUsablePins { get; init; }

    [JsonPropertyName("warningMessage")]
    public string? WarningMessage { get; init; }
}

/// <summary>
/// Abstraction over <c>./js/tokenGeneratorInterop.js</c> so <c>TokenGenerator.razor</c> is cleanly unit-testable via bUnit.
/// </summary>
public interface ITokenGeneratorJsInterop : IAsyncDisposable
{
    ValueTask<TokenMeshStats> InitializeAsync(
        ElementReference canvasContainer,
        TokenPresetDto initialPreset,
        string viewMode,
        CancellationToken cancellationToken = default);

    ValueTask<TokenMeshStats> UpdateTokenAsync(
        TokenPresetDto preset,
        string viewMode,
        CancellationToken cancellationToken = default);

    ValueTask SetCameraViewAsync(string presetView, CancellationToken cancellationToken = default);

    ValueTask ExportStlAsync(string exportTarget, string fileName, CancellationToken cancellationToken = default);

    ValueTask Export3MfAsync(string exportTarget, string fileName, CancellationToken cancellationToken = default);

    ValueTask<string> NormalizeRasterDataUriAsync(string dataUri, int maxSize, CancellationToken cancellationToken = default);
}
