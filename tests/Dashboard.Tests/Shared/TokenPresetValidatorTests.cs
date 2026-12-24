using Dashboard.Shared.Models;
using Xunit;

namespace Dashboard.Tests.Shared;

public sealed class TokenPresetValidatorTests
{
    [Fact]
    public void Evaluate_DefaultPreset_ProducesSafeUnclampedSocketsAndPegs()
    {
        var preset = new TokenPresetDto { Name = "Default 40mm" };

        var report = TokenPresetValidator.Evaluate(preset);

        Assert.Equal(2.0, report.HalfBaseHeightMm);
        Assert.Equal(1.4, report.MaxSafeSocketDepthMm);
        Assert.Equal(0.9, report.EffectiveSocketDepthMm);
        Assert.Equal(1.4, report.EffectivePegHeightMm);
        Assert.True(report.HasUsablePins);
        Assert.False(report.IsClamped);
        Assert.Null(report.WarningMessage);
    }

    [Fact]
    public void Evaluate_DeepEngraving_ClampsSocketDepthAndShrinksPegHeight()
    {
        var preset = new TokenPresetDto
        {
            Name = "Engraved Token",
            ThicknessMm = 3.6,
            FrontFace = new TokenFaceReliefDto
            {
                TopRimText = "DEEP",
                TextDepthMm = -0.8
            },
            SplitBody = new SplitBodyOptionsDto
            {
                Enabled = true,
                PinCount = 2,
                PinHeightMm = 1.4,
                ClearanceToleranceMm = 0.2
            }
        };

        var report = TokenPresetValidator.Evaluate(preset);

        Assert.Equal(1.8, report.HalfBaseHeightMm);
        Assert.Equal(0.4, report.MaxSafeSocketDepthMm);
        Assert.Equal(0.4, report.EffectiveSocketDepthMm);
        Assert.Equal(0.4, report.EffectivePegHeightMm);
        Assert.True(report.HasUsablePins);
        Assert.True(report.IsClamped);
        Assert.NotNull(report.WarningMessage);
    }

    [Fact]
    public void Evaluate_ThroughHoleRisk_OmitsPinsWhenUsablePegHeightBelowMinimum()
    {
        var preset = new TokenPresetDto
        {
            Name = "Too Thin Token",
            ThicknessMm = 2.4,
            FrontFace = new TokenFaceReliefDto
            {
                Enabled = true,
                DepthMm = -0.6
            }
        };

        var report = TokenPresetValidator.Evaluate(preset);

        Assert.Equal(1.2, report.HalfBaseHeightMm);
        Assert.Equal(0.0, report.MaxSafeSocketDepthMm);
        Assert.Equal(0.0, report.EffectiveSocketDepthMm);
        Assert.Equal(0.0, report.EffectivePegHeightMm);
        Assert.False(report.HasUsablePins);
        Assert.True(report.IsClamped);
        Assert.NotNull(report.WarningMessage);
    }

    [Fact]
    public void Normalize_HeightmapMode_ClampsNegativeDepthToZero()
    {
        var preset = new TokenPresetDto
        {
            Name = "Heightmap Test",
            FrontFace = new TokenFaceReliefDto
            {
                Enabled = true,
                UseHeightmap = true,
                DepthMm = -0.8
            },
            BackFace = new TokenFaceReliefDto
            {
                Enabled = true,
                UseHeightmap = false,
                DepthMm = -0.8
            }
        };

        var normalized = TokenPresetValidator.Normalize(preset);

        Assert.Equal(0.0, normalized.FrontFace.DepthMm);
        Assert.Equal(-0.8, normalized.BackFace.DepthMm);
    }

    [Fact]
    public void Normalize_ClampsOutOfRangeDimensionsAndPinCounts()
    {
        var preset = new TokenPresetDto
        {
            Name = "  ",
            DiameterMm = 500,
            ThicknessMm = 0.5,
            RimWidthMm = 50,
            RimReliefMm = 10,
            BaseColorHex = "not-a-color",
            SplitBody = new SplitBodyOptionsDto
            {
                PinCount = 99,
                PinDiameterMm = 0.2,
                PinHeightMm = 20,
                ClearanceToleranceMm = 5,
                PartSpacingMm = 100
            }
        };

        var normalized = TokenPresetValidator.Normalize(preset);

        Assert.Equal("Untitled Token", normalized.Name);
        Assert.Equal(100.0, normalized.DiameterMm);
        Assert.Equal(2.4, normalized.ThicknessMm);
        Assert.Equal(8.0, normalized.RimWidthMm);
        Assert.Equal(2.5, normalized.RimReliefMm);
        Assert.Equal("#1d70d6", normalized.BaseColorHex);
        Assert.Equal(4, normalized.SplitBody.PinCount);
        Assert.Equal(2.0, normalized.SplitBody.PinDiameterMm);
        Assert.Equal(4.0, normalized.SplitBody.PinHeightMm);
        Assert.Equal(0.5, normalized.SplitBody.ClearanceToleranceMm);
        Assert.Equal(20.0, normalized.SplitBody.PartSpacingMm);
    }
}
