using Dashboard.Shared.Models;
using Xunit;

namespace Dashboard.Tests.Shared;

public sealed class TokenArtworkUploadValidatorTests
{
    [Theory]
    [InlineData("emblem.svg", "image/svg+xml")]
    [InlineData("emblem.svg", "")]
    [InlineData("emblem.svg", "application/octet-stream")]
    [InlineData("EMBLEM.SVG", "application/octet-stream")]
    public void ValidateMetadata_ValidSvg_ReturnsSvgKindAndCanonicalMime(string fileName, string contentType)
    {
        var result = TokenArtworkUploadValidator.ValidateMetadata(fileName, contentType, 1024);

        Assert.True(result.IsValid);
        Assert.Equal(TokenArtworkKind.Svg, result.Kind);
        Assert.Equal("image/svg+xml", result.CanonicalMimeType);
        Assert.Equal(TokenPresetValidator.MaxSvgBytes, result.MaxAllowedBytes);
        Assert.Null(result.ErrorMessage);
    }

    [Theory]
    [InlineData("icon.png", "", "image/png")]
    [InlineData("icon.png", "application/octet-stream", "image/png")]
    [InlineData("photo.jpg", "", "image/jpeg")]
    [InlineData("photo.jpeg", "application/octet-stream", "image/jpeg")]
    [InlineData("PHOTO.JPG", "", "image/jpeg")]
    [InlineData("graphic.webp", "", "image/webp")]
    [InlineData("graphic.webp", "application/octet-stream", "image/webp")]
    public void ValidateMetadata_ValidRasterWithMissingOrGenericMime_FallsBackToExtensionMime(
        string fileName,
        string contentType,
        string expectedMime)
    {
        var result = TokenArtworkUploadValidator.ValidateMetadata(fileName, contentType, 4096);

        Assert.True(result.IsValid);
        Assert.Equal(TokenArtworkKind.Raster, result.Kind);
        Assert.Equal(expectedMime, result.CanonicalMimeType);
        Assert.Equal(TokenPresetValidator.MaxRasterUploadBytes, result.MaxAllowedBytes);
        Assert.Null(result.ErrorMessage);
    }

    [Theory]
    [InlineData("1000012345", "image/jpeg", "image/jpeg")]
    [InlineData("1000012345", "image/jpg", "image/jpeg")]
    [InlineData("1000012345", "image/png", "image/png")]
    [InlineData("1000012345", "image/webp", "image/webp")]
    public void ValidateMetadata_ExtensionlessMediaStoreImage_NormalizesHeaderMime(
        string fileName,
        string contentType,
        string expectedMime)
    {
        var result = TokenArtworkUploadValidator.ValidateMetadata(fileName, contentType, 2048);

        Assert.True(result.IsValid);
        Assert.Equal(TokenArtworkKind.Raster, result.Kind);
        Assert.Equal(expectedMime, result.CanonicalMimeType);
        Assert.Equal(TokenPresetValidator.MaxRasterUploadBytes, result.MaxAllowedBytes);
        Assert.Null(result.ErrorMessage);
    }

    [Theory]
    [InlineData("notes.pdf", "application/pdf")]
    [InlineData("readme.txt", "text/plain")]
    [InlineData("anim.gif", "image/gif")]
    [InlineData("1000012345", "application/octet-stream")]
    [InlineData("", "")]
    public void ValidateMetadata_UnsupportedFile_ReturnsInvalidUnsupported(string fileName, string contentType)
    {
        var result = TokenArtworkUploadValidator.ValidateMetadata(fileName, contentType, 512);

        Assert.False(result.IsValid);
        Assert.Equal(TokenArtworkKind.Unsupported, result.Kind);
        Assert.Null(result.CanonicalMimeType);
        Assert.Equal(0, result.MaxAllowedBytes);
        Assert.Contains("Unsupported file", result.ErrorMessage);
    }

    [Fact]
    public void ValidateMetadata_ZeroByteFile_ReturnsEmptyFileError()
    {
        var result = TokenArtworkUploadValidator.ValidateMetadata("empty.png", "image/png", 0);

        Assert.False(result.IsValid);
        Assert.Equal(TokenArtworkKind.Raster, result.Kind);
        Assert.Equal("image/png", result.CanonicalMimeType);
        Assert.Contains("empty", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateMetadata_SizeBoundaries_EnforceExactSvgAndRasterLimits()
    {
        var svgAtLimit = TokenArtworkUploadValidator.ValidateMetadata(
            "exact.svg",
            "image/svg+xml",
            TokenPresetValidator.MaxSvgBytes);
        var svgOverLimit = TokenArtworkUploadValidator.ValidateMetadata(
            "too-big.svg",
            "image/svg+xml",
            TokenPresetValidator.MaxSvgBytes + 1);
        var rasterAtLimit = TokenArtworkUploadValidator.ValidateMetadata(
            "exact.png",
            "image/png",
            TokenPresetValidator.MaxRasterUploadBytes);
        var rasterOverLimit = TokenArtworkUploadValidator.ValidateMetadata(
            "too-big.png",
            "image/png",
            TokenPresetValidator.MaxRasterUploadBytes + 1);

        Assert.True(svgAtLimit.IsValid);
        Assert.False(svgOverLimit.IsValid);
        Assert.Contains("256 KB", svgOverLimit.ErrorMessage);

        Assert.True(rasterAtLimit.IsValid);
        Assert.False(rasterOverLimit.IsValid);
        Assert.Contains("2 MB", rasterOverLimit.ErrorMessage);
    }
}
