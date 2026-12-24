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
    public void TokenPresetDto_JsonRoundTrip_PreservesFaceReliefAndSplitBodyDefaults()
    {
        var preset = new TokenPresetDto
        {
            Id = "preset-1",
            Name = "Guild Coin",
            FrontFace = new TokenFaceReliefDto
            {
                Enabled = true,
                DepthMm = 0.9,
                Scale = 0.7,
                AssetFileName = "crest.svg"
            },
            BackFace = new TokenFaceReliefDto
            {
                Enabled = true,
                DepthMm = -0.5,
                InvertHeightmap = true
            }
        };

        var json = JsonSerializer.Serialize(preset);
        var roundTripped = JsonSerializer.Deserialize<TokenPresetDto>(json);

        Assert.NotNull(roundTripped);
        Assert.Equal(PartitionKeys.Tokens, roundTripped.PartitionKey);
        Assert.Equal(40.0, roundTripped.DiameterMm);
        Assert.True(roundTripped.FrontFace.Enabled);
        Assert.Equal("crest.svg", roundTripped.FrontFace.AssetFileName);
        Assert.True(roundTripped.BackFace.InvertHeightmap);
        Assert.True(roundTripped.SplitBody.Enabled);
        Assert.Equal(2, roundTripped.SplitBody.PinCount);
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
}
