namespace Dashboard.Shared.Models;

/// <summary>
/// Recognized artwork upload categories for 3D token face relief generation.
/// </summary>
public enum TokenArtworkKind
{
    Unsupported = 0,
    Svg = 1,
    Raster = 2
}

/// <summary>
/// Validation outcome and normalized MIME metadata for an uploaded artwork file.
/// </summary>
public sealed record TokenArtworkValidationResult(
    bool IsValid,
    TokenArtworkKind Kind,
    string? CanonicalMimeType,
    long MaxAllowedBytes,
    string? ErrorMessage);

/// <summary>
/// Pure metadata validator and MIME fallback resolver for artwork selected via Browse Files or Media Picker.
/// </summary>
public static class TokenArtworkUploadValidator
{
    public const string MediaPickerAccept = ".svg,.png,.jpg,.jpeg,.webp";

    public static TokenArtworkValidationResult ValidateMetadata(
        string? fileName,
        string? contentType,
        long fileSizeBytes)
    {
        var safeName = string.IsNullOrWhiteSpace(fileName) ? "selected file" : fileName.Trim();
        var ext = Path.GetExtension(safeName).ToLowerInvariant();
        var trimmedMime = contentType?.Trim() ?? string.Empty;

        var isSvg = ext == ".svg" || string.Equals(trimmedMime, "image/svg+xml", StringComparison.OrdinalIgnoreCase);

        string? canonicalRasterMimeFromHeader = trimmedMime.ToLowerInvariant() switch
        {
            "image/png" => "image/png",
            "image/jpeg" or "image/jpg" => "image/jpeg",
            "image/webp" => "image/webp",
            _ => null
        };

        var isAllowedRasterExt = ext is ".png" or ".jpg" or ".jpeg" or ".webp";
        var isRaster = !isSvg && (isAllowedRasterExt || (string.IsNullOrEmpty(ext) && canonicalRasterMimeFromHeader is not null));

        if (!isSvg && !isRaster)
        {
            return new TokenArtworkValidationResult(
                IsValid: false,
                Kind: TokenArtworkKind.Unsupported,
                CanonicalMimeType: null,
                MaxAllowedBytes: 0,
                ErrorMessage: $"Unsupported file '{safeName}'. Upload an SVG, PNG, JPG, or WebP image.");
        }

        var kind = isSvg ? TokenArtworkKind.Svg : TokenArtworkKind.Raster;
        var maxAllowed = isSvg ? TokenPresetValidator.MaxSvgBytes : TokenPresetValidator.MaxRasterUploadBytes;
        var canonicalMime = isSvg
            ? "image/svg+xml"
            : canonicalRasterMimeFromHeader ?? ext switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                _ => "image/png"
            };

        if (fileSizeBytes <= 0)
        {
            return new TokenArtworkValidationResult(
                IsValid: false,
                Kind: kind,
                CanonicalMimeType: canonicalMime,
                MaxAllowedBytes: maxAllowed,
                ErrorMessage: $"File '{safeName}' is empty.");
        }

        if (isSvg && fileSizeBytes > TokenPresetValidator.MaxSvgBytes)
        {
            var kb = (int)Math.Ceiling(fileSizeBytes / 1024.0);
            return new TokenArtworkValidationResult(
                IsValid: false,
                Kind: kind,
                CanonicalMimeType: canonicalMime,
                MaxAllowedBytes: maxAllowed,
                ErrorMessage: $"SVG '{safeName}' exceeds the 256 KB limit ({kb} KB). Simplify paths and try again.");
        }

        if (isRaster && fileSizeBytes > TokenPresetValidator.MaxRasterUploadBytes)
        {
            return new TokenArtworkValidationResult(
                IsValid: false,
                Kind: kind,
                CanonicalMimeType: canonicalMime,
                MaxAllowedBytes: maxAllowed,
                ErrorMessage: $"Image '{safeName}' exceeds the 2 MB upload limit.");
        }

        return new TokenArtworkValidationResult(
            IsValid: true,
            Kind: kind,
            CanonicalMimeType: canonicalMime,
            MaxAllowedBytes: maxAllowed,
            ErrorMessage: null);
    }
}
