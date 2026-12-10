using System.Text.Json;
using Glowline.Models;
using Glowline.Services;

namespace Glowline.Core.Tests;

static class OverlayLyricsTests
{
    [Test]
    static void LinesCarryTheirTimesWordsAndExtras()
    {
        var lines = new List<LrcLine>
        {
            new()
            {
                Time = 12.3456,
                Text = "Mucha culera",
                Words = new List<LrcWord> { new() { Time = 12.3456, Text = "Mucha " }, new() { Time = 12.9, Text = "culera" } },
                Background = "(ooh)",
                Romanized = "mucha",
                Translation = "A lot",
            },
            new() { Time = 20, Text = "Plain line" },
        };
        using var doc = JsonDocument.Parse(OverlayLyricsJson.Build("k#1", lines, true));
        var root = doc.RootElement;
        Assert.Equal("k#1", root.GetProperty("key").GetString());
        var first = root.GetProperty("lines")[0];
        Assert.Equal(12.346, first.GetProperty("t").GetDouble());
        Assert.Equal("Mucha", first.GetProperty("w")[0][1].GetString());
        Assert.True(first.GetProperty("w")[0][2].GetBoolean());
        Assert.False(first.GetProperty("w")[1][2].GetBoolean());
        Assert.Equal("(ooh)", first.GetProperty("b").GetString());
        Assert.Equal("A lot", first.GetProperty("tr").GetString());
        var second = root.GetProperty("lines")[1];
        Assert.False(second.TryGetProperty("w", out _));
        Assert.False(second.TryGetProperty("b", out _));
    }

    [Test]
    static void BackingVocalsCanBeLeftOut()
    {
        var lines = new List<LrcLine> { new() { Time = 1, Text = "Main", Background = "(echo)" } };
        using var doc = JsonDocument.Parse(OverlayLyricsJson.Build("k", lines, false));
        Assert.False(doc.RootElement.GetProperty("lines")[0].TryGetProperty("b", out _));
    }

    [Test]
    static void TextWithQuotesAndNewlinesStaysValidJson()
    {
        var lines = new List<LrcLine> { new() { Time = 1, Text = "He said \"hi\"\n</script>" } };
        using var doc = JsonDocument.Parse(OverlayLyricsJson.Build("k", lines, true));
        Assert.Equal("He said \"hi\"\n</script>", doc.RootElement.GetProperty("lines")[0].GetProperty("x").GetString());
    }
}

static class OverlayDesignTests
{
    [Test]
    static void DesignsStayBetweenOneAndFive()
    {
        Assert.Equal(1, OverlayDesigns.Clamp(-4));
        Assert.Equal(5, OverlayDesigns.Clamp(99));
        Assert.Equal(3, OverlayDesigns.Clamp(3));
        Assert.Equal("OverlayDesign2", OverlayDesigns.NameKey(2));
    }

    [Test]
    static void TheObsPageHasFewerLooksThanTheFloatingWindow()
    {
        Assert.Equal(3, OverlayDesigns.Clamp(5, OverlayDesigns.ObsCount));
        Assert.Equal(5, OverlayDesigns.Clamp(5));
    }
}
