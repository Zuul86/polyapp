using System.Text.Json;
using Dashboard.Shared.Models;
using Xunit;

namespace Dashboard.Tests.Shared;

public sealed class SharedModelsTests
{
    [Fact]
    public void PartitionKeys_All_ContainsExpectedKeysCaseInsensitively()
    {
        Assert.Equal(3, PartitionKeys.All.Count);
        Assert.Contains(PartitionKeys.Tokens, PartitionKeys.All);
        Assert.Contains(PartitionKeys.Widgets, PartitionKeys.All);
        Assert.Contains(PartitionKeys.PrintHistory, PartitionKeys.All);
        Assert.Contains("WIDGETS", PartitionKeys.All);
        Assert.Contains("Print-History", PartitionKeys.All);
        Assert.DoesNotContain("unknown", PartitionKeys.All);
    }

    [Fact]
    public void WidgetConfigDto_JsonRoundTrip_PreservesCamelCaseContract()
    {
        var original = new WidgetConfigDto
        {
            Id = "widget-octoprint",
            Title = "OctoPrint",
            Description = "Local print server",
            Url = "http://octoprint.local",
            Icon = "bi-printer",
            Category = "3D Printing",
            IsPrivate = true,
            IsInternal = false,
            SortOrder = 7,
            OwnerEmail = "owner@local.test"
        };

        var json = JsonSerializer.Serialize(original);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("widget-octoprint", root.GetProperty("id").GetString());
        Assert.Equal(PartitionKeys.Widgets, root.GetProperty("partitionKey").GetString());
        Assert.Equal("OctoPrint", root.GetProperty("title").GetString());
        Assert.Equal("http://octoprint.local", root.GetProperty("url").GetString());
        Assert.True(root.GetProperty("isPrivate").GetBoolean());
        Assert.False(root.GetProperty("isInternal").GetBoolean());
        Assert.Equal(7, root.GetProperty("sortOrder").GetInt32());

        var roundTripped = JsonSerializer.Deserialize<WidgetConfigDto>(json);
        Assert.NotNull(roundTripped);
        Assert.Equal(original, roundTripped);
    }

    [Fact]
    public void PrintMonitorFeedDto_JsonRoundTrip_PreservesCurrentAndRecentJobs()
    {
        var feed = new PrintMonitorFeedDto
        {
            Current = new PrintStatusDto
            {
                Id = "print-latest",
                PrinterName = "Bambu Lab A1",
                State = "Printing",
                JobName = "Token_40mm.3mf",
                ProgressPercent = 64,
                CurrentLayer = 13,
                TotalLayers = 20,
                RemainingMinutes = 12,
                NozzleTempCelsius = 220.5,
                BedTempCelsius = 60.0,
                FilamentSlots =
                [
                    new FilamentSlotDto { SlotIndex = 1, Material = "PLA Basic", ColorHex = "#00AE42", IsActive = true },
                    new FilamentSlotDto { SlotIndex = 2, Material = "PETG HF", ColorHex = "#38BDF8", IsActive = false }
                ]
            },
            RecentJobs =
            [
                new PrintStatusDto
                {
                    Id = "job-1",
                    State = "Finished",
                    JobName = "Pins_Test.3mf",
                    ProgressPercent = 100,
                    CurrentLayer = 10,
                    TotalLayers = 10
                }
            ]
        };

        var json = JsonSerializer.Serialize(feed);
        var roundTripped = JsonSerializer.Deserialize<PrintMonitorFeedDto>(json);

        Assert.NotNull(roundTripped);
        Assert.NotNull(roundTripped.Current);
        Assert.Equal("print-latest", roundTripped.Current.Id);
        Assert.Equal(PartitionKeys.PrintHistory, roundTripped.Current.PartitionKey);
        Assert.Equal(2, roundTripped.Current.FilamentSlots.Count);
        Assert.True(roundTripped.Current.FilamentSlots[0].IsActive);
        Assert.Single(roundTripped.RecentJobs);
        Assert.Equal("job-1", roundTripped.RecentJobs[0].Id);
    }

    [Fact]
    public void TokenPresetDto_JsonRoundTrip_PreservesIndependentFacesAndColors()
    {
        var preset = new TokenPresetDto
        {
            Id = "preset-1",
            Name = "Guild Coin",
            BaseColorHex = "#1d70d6",
            AccentColorHex = "#facc15",
            FrontFace = new TokenFaceReliefDto
            {
                TopRimText = "NEW WORLD",
                BottomRimText = "RIDERS",
                TextSizeMm = 3.0,
                TextDepthMm = 0.8,
                Enabled = true,
                DepthMm = 0.8,
                Scale = 0.6,
                BuiltInIcon = "shield",
                AssetFileName = "crest.svg"
            },
            BackFace = new TokenFaceReliefDto
            {
                TopRimText = "GUILD",
                BottomRimText = "2026",
                TextSizeMm = 2.5,
                TextDepthMm = -0.4,
                Enabled = true,
                DepthMm = 0.6,
                UseHeightmap = true,
                InvertHeightmap = true
            }
        };

        var json = JsonSerializer.Serialize(preset);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("#1d70d6", root.GetProperty("baseColorHex").GetString());
        Assert.Equal("#facc15", root.GetProperty("accentColorHex").GetString());
        Assert.Equal("NEW WORLD", root.GetProperty("frontFace").GetProperty("topRimText").GetString());
        Assert.Equal("GUILD", root.GetProperty("backFace").GetProperty("topRimText").GetString());
        Assert.Equal("shield", root.GetProperty("frontFace").GetProperty("builtInIcon").GetString());
        Assert.True(root.GetProperty("backFace").GetProperty("useHeightmap").GetBoolean());

        var roundTripped = JsonSerializer.Deserialize<TokenPresetDto>(json);

        Assert.NotNull(roundTripped);
        Assert.Equal(PartitionKeys.Tokens, roundTripped.PartitionKey);
        Assert.Equal(40.0, roundTripped.DiameterMm);
        Assert.Equal("NEW WORLD", roundTripped.FrontFace.TopRimText);
        Assert.Equal("RIDERS", roundTripped.FrontFace.BottomRimText);
        Assert.Equal("GUILD", roundTripped.BackFace.TopRimText);
        Assert.Equal("crest.svg", roundTripped.FrontFace.AssetFileName);
        Assert.True(roundTripped.BackFace.UseHeightmap);
        Assert.True(roundTripped.BackFace.InvertHeightmap);
        Assert.True(roundTripped.SplitBody.Enabled);
        Assert.Equal(2, roundTripped.SplitBody.PinCount);
        Assert.Equal(3.2, roundTripped.SplitBody.PinDiameterMm);
        Assert.Equal(1.4, roundTripped.SplitBody.PinHeightMm);
        Assert.Equal(0.2, roundTripped.SplitBody.ClearanceToleranceMm);
    }

    [Fact]
    public void HealthStatusDto_JsonRoundTrip_PreservesExpectedDefaults()
    {
        var dto = new HealthStatusDto { UptimeSeconds = 123 };

        var json = JsonSerializer.Serialize(dto);
        var roundTripped = JsonSerializer.Deserialize<HealthStatusDto>(json);

        Assert.NotNull(roundTripped);
        Assert.Equal("Healthy", roundTripped.Status);
        Assert.Equal("Dashboard.Api", roundTripped.Service);
        Assert.Equal("InMemoryFallback", roundTripped.StorageMode);
        Assert.Equal(123, roundTripped.UptimeSeconds);
    }

    [Fact]
    public void PersistedDtos_InheritFromUserItemDocument_WithExpectedBaseProperties()
    {
        UserItemDocument widget = new WidgetConfigDto { Title = "Tile", Url = "https://example.com" };
        UserItemDocument token = new TokenPresetDto { Name = "Coin" };
        UserItemDocument print = new PrintStatusDto();

        Assert.Equal(PartitionKeys.Widgets, widget.PartitionKey);
        Assert.Equal(PartitionKeys.Tokens, token.PartitionKey);
        Assert.Equal(PartitionKeys.PrintHistory, print.PartitionKey);
        Assert.False(string.IsNullOrWhiteSpace(widget.Id));
    }
}
