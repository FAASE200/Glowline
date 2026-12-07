using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline.Core.Tests;

static class TranslationTests
{
    [Test]
    static void ParsesTextAndDetectedLanguage()
    {
        // Raw string: the \n stays as the two characters JSON expects.
        var json = """[[["Hola\n","Hello\n",null,null,10],["mundo","world",null,null,10]],null,"en"]""";
        var (text, detected) = TranslationService.ParseResponse(json);
        Assert.Equal("Hola\nmundo", text);
        Assert.Equal("en", detected);
    }

    [Test]
    static void RejectsUnexpectedReplies()
    {
        Assert.Throws<ExternalDataException>(() => TranslationService.ParseResponse("{}"));
        Assert.Throws<ExternalDataException>(() => TranslationService.ParseResponse("[]"));
    }

    [Test]
    static void SplitsLinesOnlyWhenTheCountMatches()
    {
        var parts = TranslationService.SplitLines("uno \r\n dos\ntres", 3);
        Assert.NotNull(parts);
        Assert.Equal("dos", parts![1]);
        Assert.Null(TranslationService.SplitLines("uno\ndos", 3));
    }

    [Test]
    static void EveryAppLanguageHasACode()
    {
        foreach (AppLanguage language in Enum.GetValues<AppLanguage>())
            Assert.True(TranslationService.LanguageCode(language).Length >= 2);
        Assert.Equal("zh-CN", TranslationService.LanguageCode(AppLanguage.ChineseSimplified));
    }

    [Test]
    static void DisplayLinesCarryTheirTranslation()
    {
        var source = new List<LrcLine>
        {
            new() { Time = 1, Text = "one" },
            new() { Time = 2, Text = "two" },
        };
        var lines = LyricsService.BuildDisplayLines(source, null, romanize: false, new[] { "uno", "" });
        Assert.Equal("uno", lines[0].Translation);
        Assert.Equal("", lines[1].Translation);
        Assert.Equal("", LyricsService.BuildDisplayLines(source, null, romanize: false)[0].Translation);
    }
}

static class LineTranslationTests
{
    [Test]
    static void EachLineKeepsItsTranslationAndLanguage()
    {
        var lines = TranslationService.ParseLines("""[["te amo","ko"],["siempre aquí","en"]]""", 2);
        Assert.Equal("te amo", lines[0].Text);
        Assert.Equal("ko", lines[0].Detected);
        Assert.Equal("siempre aquí", lines[1].Text);
        Assert.Equal("en", lines[1].Detected);
    }

    [Test]
    static void PlainEntriesAndASingleLineAreRead()
    {
        var plain = TranslationService.ParseLines("""["uno","dos"]""", 2);
        Assert.Equal("dos", plain[1].Text);
        Assert.Null(plain[1].Detected);
        var single = TranslationService.ParseLines("""["hola","en"]""", 1);
        Assert.Equal("hola", single[0].Text);
        Assert.Equal("en", single[0].Detected);
    }

    [Test]
    static void AMissingLineIsRejectedRatherThanShifted()
    {
        Assert.Throws<ExternalDataException>(() => TranslationService.ParseLines("""[["uno","en"]]""", 2));
        Assert.Throws<ExternalDataException>(() => TranslationService.ParseLines("{}", 1));
        Assert.Throws<ExternalDataException>(() => TranslationService.ParseLines("""[1,2]""", 2));
    }
}
