namespace Dashboard.Shared.Models;

/// <summary>
/// Computed physical print-safety metrics for a <see cref="TokenPresetDto"/>'s split-body halves, underside sockets, and printable pegs.
/// </summary>
public sealed record TokenPresetSafetyReport(
    double HalfBaseHeightMm,
    double MaxSafeSocketDepthMm,
    double EffectiveSocketDepthMm,
    double EffectivePegHeightMm,
    bool HasUsablePins,
    bool IsClamped,
    string? WarningMessage);

/// <summary>
/// Pure clamping and FDM print-safety evaluator shared between UI validation and 3D geometry generation.
/// </summary>
public static class TokenPresetValidator
{
    public const long MaxSvgBytes = 256 * 1024;
    public const long MaxRasterUploadBytes = 2 * 1024 * 1024;
    public const int MaxRasterDimensionPx = 256;

    public const double MinHalfBaseHeightMm = 1.2;
    public const double MinSolidWallMm = 0.6;
    public const double MinUsablePegHeightMm = 0.4;

    public static TokenPresetDto Normalize(TokenPresetDto preset)
    {
        ArgumentNullException.ThrowIfNull(preset);

        var diameter = Math.Clamp(preset.DiameterMm, 20.0, 100.0);
        var maxRimWidth = Math.Min(8.0, Math.Max(1.0, diameter * 0.25));

        return preset with
        {
            Name = string.IsNullOrWhiteSpace(preset.Name) ? "Untitled Token" : preset.Name.Trim(),
            DiameterMm = Round4(diameter),
            ThicknessMm = Round4(Math.Clamp(preset.ThicknessMm, 2.4, 12.0)),
            RimWidthMm = Round4(Math.Clamp(preset.RimWidthMm, 1.0, maxRimWidth)),
            RimReliefMm = Round4(Math.Clamp(preset.RimReliefMm, 0.2, 2.5)),
            BaseColorHex = NormalizeHexColor(preset.BaseColorHex, "#1d70d6"),
            AccentColorHex = NormalizeHexColor(preset.AccentColorHex, "#facc15"),
            FrontFace = NormalizeFace(preset.FrontFace ?? new TokenFaceReliefDto()),
            BackFace = NormalizeFace(preset.BackFace ?? new TokenFaceReliefDto()),
            SplitBody = NormalizeSplitBody(preset.SplitBody ?? new SplitBodyOptionsDto())
        };
    }

    public static TokenPresetSafetyReport Evaluate(TokenPresetDto preset)
    {
        var normalized = Normalize(preset);
        var halfBase = Round4(Math.Max(MinHalfBaseHeightMm, normalized.ThicknessMm / 2.0));

        var frontEngrave = ComputeMaxEngraveDepth(normalized.FrontFace);
        var backEngrave = ComputeMaxEngraveDepth(normalized.BackFace);
        var maxEngrave = Math.Max(frontEngrave, backEngrave);

        var maxSafeSocket = Round4(Math.Max(0.0, halfBase - maxEngrave - MinSolidWallMm));

        if (!normalized.SplitBody.Enabled || normalized.SplitBody.PinCount == 0)
        {
            return new TokenPresetSafetyReport(
                HalfBaseHeightMm: halfBase,
                MaxSafeSocketDepthMm: maxSafeSocket,
                EffectiveSocketDepthMm: 0.0,
                EffectivePegHeightMm: 0.0,
                HasUsablePins: false,
                IsClamped: false,
                WarningMessage: null);
        }

        var clearance = normalized.SplitBody.ClearanceToleranceMm;
        var requestedSocket = Round4((normalized.SplitBody.PinHeightMm / 2.0) + clearance);
        var effectiveSocket = Round4(Math.Clamp(requestedSocket, 0.0, maxSafeSocket));
        var effectivePeg = Round4(Math.Max(0.0, 2.0 * (effectiveSocket - clearance)));

        if (effectivePeg < MinUsablePegHeightMm)
        {
            var reason = maxEngrave > 0
                ? $"Half thickness ({halfBase:F2} mm) minus engraving ({maxEngrave:F2} mm) leaves too little wall for alignment sockets; pins omitted."
                : $"Half thickness ({halfBase:F2} mm) is too thin for alignment sockets with {clearance:F2} mm clearance; pins omitted.";

            return new TokenPresetSafetyReport(
                HalfBaseHeightMm: halfBase,
                MaxSafeSocketDepthMm: maxSafeSocket,
                EffectiveSocketDepthMm: 0.0,
                EffectivePegHeightMm: 0.0,
                HasUsablePins: false,
                IsClamped: true,
                WarningMessage: reason);
        }

        var isClamped = effectiveSocket < requestedSocket;
        var warning = isClamped
            ? $"Alignment sockets clamped to {effectiveSocket:F2} mm (pegs shrunk to {effectivePeg:F2} mm) to keep at least {MinSolidWallMm:F1} mm of solid wall."
            : null;

        return new TokenPresetSafetyReport(
            HalfBaseHeightMm: halfBase,
            MaxSafeSocketDepthMm: maxSafeSocket,
            EffectiveSocketDepthMm: effectiveSocket,
            EffectivePegHeightMm: effectivePeg,
            HasUsablePins: true,
            IsClamped: isClamped,
            WarningMessage: warning);
    }

    private static TokenFaceReliefDto NormalizeFace(TokenFaceReliefDto face)
    {
        var depth = Math.Clamp(face.DepthMm, -2.0, 2.5);
        if (face.UseHeightmap && depth < 0.0)
        {
            depth = 0.0;
        }

        return face with
        {
            TopRimText = (face.TopRimText ?? string.Empty).Trim(),
            BottomRimText = (face.BottomRimText ?? string.Empty).Trim(),
            TextSizeMm = Round4(Math.Clamp(face.TextSizeMm, 1.5, 8.0)),
            TextDepthMm = Round4(Math.Clamp(face.TextDepthMm, -2.0, 2.5)),
            DepthMm = Round4(depth),
            Scale = Round4(Math.Clamp(face.Scale, 0.2, 0.95))
        };
    }

    private static SplitBodyOptionsDto NormalizeSplitBody(SplitBodyOptionsDto split) =>
        split with
        {
            PinCount = Math.Clamp(split.PinCount, 0, 4),
            PinDiameterMm = Round4(Math.Clamp(split.PinDiameterMm, 2.0, 6.0)),
            PinHeightMm = Round4(Math.Clamp(split.PinHeightMm, 0.6, 4.0)),
            ClearanceToleranceMm = Round4(Math.Clamp(split.ClearanceToleranceMm, 0.05, 0.5)),
            PartSpacingMm = Round4(Math.Clamp(split.PartSpacingMm, 2.0, 20.0))
        };

    private static double ComputeMaxEngraveDepth(TokenFaceReliefDto face)
    {
        var textEngrave = Math.Max(0.0, -face.TextDepthMm);
        var artEngrave = face.Enabled && !face.UseHeightmap ? Math.Max(0.0, -face.DepthMm) : 0.0;
        return Math.Max(textEngrave, artEngrave);
    }

    private static string NormalizeHexColor(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var trimmed = value.Trim();
        return trimmed.Length == 7 && trimmed[0] == '#' ? trimmed : fallback;
    }

    private static double Round4(double value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);
}
