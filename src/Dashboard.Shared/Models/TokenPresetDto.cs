using System.Text.Json.Serialization;

namespace Dashboard.Shared.Models;

/// <summary>
/// Curved rim text and center embossing/engraving configuration for either the front or back face of a 3D token.
/// </summary>
public sealed record TokenFaceReliefDto
{
    [JsonPropertyName("topRimText")]
    public string TopRimText { get; init; } = string.Empty;

    [JsonPropertyName("bottomRimText")]
    public string BottomRimText { get; init; } = string.Empty;

    [JsonPropertyName("textSizeMm")]
    public double TextSizeMm { get; init; } = 2.8;

    /// <summary>
    /// Positive values emboss (raise above face); negative values engrave (cut into face).
    /// </summary>
    [JsonPropertyName("textDepthMm")]
    public double TextDepthMm { get; init; } = 0.8;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }

    /// <summary>
    /// Positive values emboss (raise above face); negative values engrave (cut into face).
    /// When <see cref="UseHeightmap"/> is true, negative values are clamped to 0 (emboss-only).
    /// </summary>
    [JsonPropertyName("depthMm")]
    public double DepthMm { get; init; } = 0.8;

    [JsonPropertyName("scale")]
    public double Scale { get; init; } = 0.55;

    /// <summary>
    /// For raster uploads: false extrudes a crisp flat-top silhouette (ideal for two-color FDM swaps);
    /// true builds a continuous grayscale heightmap mesh (emboss-only).
    /// </summary>
    [JsonPropertyName("useHeightmap")]
    public bool UseHeightmap { get; init; }

    [JsonPropertyName("invertHeightmap")]
    public bool InvertHeightmap { get; init; }

    /// <summary>
    /// Optional built-in starter SVG icon key ("star", "shield", "gear") used when <see cref="AssetDataUri"/> is empty.
    /// </summary>
    [JsonPropertyName("builtInIcon")]
    public string? BuiltInIcon { get; init; }

    /// <summary>
    /// Optional SVG or downscaled PNG data URI for the face graphic.
    /// </summary>
    [JsonPropertyName("assetDataUri")]
    public string? AssetDataUri { get; init; }

    [JsonPropertyName("assetFileName")]
    public string? AssetFileName { get; init; }
}

/// <summary>
/// Split-body optimization settings for printing two flat-bottomed halves on Z = 0 with underside alignment sockets and printable pegs.
/// </summary>
public sealed record SplitBodyOptionsDto
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; } = true;

    [JsonPropertyName("pinCount")]
    public int PinCount { get; init; } = 2;

    [JsonPropertyName("pinDiameterMm")]
    public double PinDiameterMm { get; init; } = 3.2;

    [JsonPropertyName("pinHeightMm")]
    public double PinHeightMm { get; init; } = 1.4;

    /// <summary>
    /// Radial &amp; axial clearance added to each underside alignment socket for reliable FDM fit.
    /// </summary>
    [JsonPropertyName("clearanceToleranceMm")]
    public double ClearanceToleranceMm { get; init; } = 0.2;

    [JsonPropertyName("partSpacingMm")]
    public double PartSpacingMm { get; init; } = 6.0;
}

/// <summary>
/// Parametric 3D token preset stored under partitionKey <c>"tokens"</c>.
/// </summary>
public sealed record TokenPresetDto : UserItemDocument
{
    [JsonPropertyName("partitionKey")]
    public override string PartitionKey { get; init; } = PartitionKeys.Tokens;

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("diameterMm")]
    public double DiameterMm { get; init; } = 40.0;

    [JsonPropertyName("thicknessMm")]
    public double ThicknessMm { get; init; } = 4.0;

    [JsonPropertyName("rimWidthMm")]
    public double RimWidthMm { get; init; } = 2.6;

    [JsonPropertyName("rimReliefMm")]
    public double RimReliefMm { get; init; } = 0.8;

    [JsonPropertyName("baseColorHex")]
    public string BaseColorHex { get; init; } = "#1d70d6";

    [JsonPropertyName("accentColorHex")]
    public string AccentColorHex { get; init; } = "#facc15";

    [JsonPropertyName("frontFace")]
    public TokenFaceReliefDto FrontFace { get; init; } = new()
    {
        TopRimText = "MINI APP HUB",
        BottomRimText = "3D TOKEN",
        TextSizeMm = 2.8,
        TextDepthMm = 0.8,
        Enabled = true,
        DepthMm = 0.8,
        Scale = 0.55,
        BuiltInIcon = "star"
    };

    [JsonPropertyName("backFace")]
    public TokenFaceReliefDto BackFace { get; init; } = new()
    {
        TopRimText = "POLYAPP",
        BottomRimText = "2026",
        TextSizeMm = 2.8,
        TextDepthMm = 0.8,
        Enabled = false,
        DepthMm = 0.8,
        Scale = 0.55
    };

    [JsonPropertyName("splitBody")]
    public SplitBodyOptionsDto SplitBody { get; init; } = new();
}
