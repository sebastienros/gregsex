using GregsEx.Playground;

namespace GregsEx.Playground.Tests;

public sealed class PlaygroundTests
{
    [Fact]
    public void EverySampleRunsWithoutErrorsAndMatches()
    {
        foreach (var sample in PlaygroundSamples.All)
        {
            var result = PlaygroundEngine.Run(
                sample.State.Profile,
                sample.State.Pattern,
                sample.State.Input,
                sample.State.Replacement,
                sample.State.Options,
                PlaygroundView.Matches);

            Assert.Null(result.Error);
            Assert.NotEmpty(result.Matches);
        }
    }

    [Fact]
    public void EveryProfileIsCoveredBySamples()
    {
        var sampleProfiles = PlaygroundSamples.All.Select(s => s.State.Profile).ToHashSet();
        foreach (var info in PlaygroundOptions.Profiles)
        {
            Assert.Contains(info.Profile, sampleProfiles);
        }
    }

    [Fact]
    public void TintGrammarsHaveNoMissingIncludesAndHighlightPatterns()
    {
        var highlighter = new PlaygroundHighlighter();

        foreach (var grammar in Enum.GetValues<PlaygroundGrammar>())
        {
            Assert.Empty(highlighter.GetMissingGrammars(grammar));
            var html = highlighter.HighlightPattern(@"(?<year>\d{4})-[a-z]+", grammar);
            Assert.Contains("tint", html, StringComparison.Ordinal);
            Assert.Contains("year", html, StringComparison.Ordinal);
            Assert.Contains("<span", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void StateRoundTripsThroughUrlHash()
    {
        foreach (var sample in PlaygroundSamples.All)
        {
            var hash = sample.State.ToHash();
            Assert.False(string.IsNullOrWhiteSpace(hash));

            var restored = PlaygroundState.FromHash("#" + hash);
            Assert.NotNull(restored);
            Assert.Equal(sample.State.Profile, restored.Profile);
            Assert.Equal(sample.State.Pattern, restored.Pattern);
            Assert.Equal(sample.State.Input, restored.Input);
            Assert.Equal(sample.State.Replacement, restored.Replacement);
            Assert.Equal(sample.State.Options, restored.Options);
        }

        Assert.Null(PlaygroundState.FromHash(""));
        Assert.Null(PlaygroundState.FromHash("#not-valid-base64!!!"));
    }

    [Fact]
    public void EcmaScriptSupportsReplaceSplitAndNamedGroups()
    {
        var opts = new PlaygroundOptions { EcmaGlobal = true, EcmaUnicode = true };
        var result = PlaygroundEngine.Run(
            PlaygroundProfile.EcmaScript,
            @"(?<k>[a-z]+)=(?<v>\d+)",
            "a=1, b=22",
            "$<v>:$<k>",
            opts,
            PlaygroundView.Split);

        Assert.Null(result.Error);
        Assert.Equal(2, result.Matches.Count);
        Assert.Equal("1:a, 22:b", result.ReplacementOutput);
        Assert.NotNull(result.SplitItems);
        Assert.NotEmpty(result.SplitItems);
        Assert.Contains("k", result.NamedGroups);
        Assert.Contains("v", result.NamedGroups);
    }

    [Fact]
    public void Pcre2SupportsRecursionMarksUtf8AndReplace()
    {
        var opts = new PlaygroundOptions { Pcre2Utf = true, Pcre2Utf8 = true };
        var result = PlaygroundEngine.Run(
            PlaygroundProfile.Pcre2,
            @"\b\w+=\K(?:\d+(*MARK:num)|[a-z]+(*MARK:word))",
            "café x=42 y=ok",
            "[$0]",
            opts,
            PlaygroundView.Replace);

        Assert.Null(result.Error);
        Assert.Equal(2, result.Matches.Count);
        Assert.Equal("42", result.Matches[0].Value);
        Assert.Equal("num", result.Matches[0].Mark);
        Assert.Equal("ok", result.Matches[1].Value);
        Assert.Equal("word", result.Matches[1].Mark);
        Assert.Equal("café x=[42] y=[ok]", result.ReplacementOutput);
        // UTF-8 byte offset after "café " (5 chars, 6 bytes) + "x=" (2 bytes) = 8 bytes, char offset = 7.
        Assert.Equal(8, result.Matches[0].Start);
        Assert.Equal(7, result.Matches[0].CharStart);
    }

    [Fact]
    public void PosixExtendedSelectsLeftmostLongest()
    {
        var result = PlaygroundEngine.Run(
            PlaygroundProfile.PosixExtended,
            @"(a|aa)(a?)",
            "aa",
            "",
            new PlaygroundOptions(),
            PlaygroundView.Matches);

        Assert.Null(result.Error);
        var match = Assert.Single(result.Matches);
        Assert.Equal("aa", match.Value);
        Assert.Equal("aa", match.Groups[1].Value);
        Assert.True(match.Groups[2].Participated);
        Assert.Equal("", match.Groups[2].Value);
    }

    [Fact]
    public void XsdWholeValueRejectsSubstringOnlyMatch()
    {
        var result = PlaygroundEngine.Run(
            PlaygroundProfile.Xsd,
            @"a",
            "ba",
            "",
            new PlaygroundOptions(),
            PlaygroundView.Matches);

        Assert.Null(result.Error);
        Assert.Empty(result.Matches);
    }

    [Fact]
    public void XPathSupportsAnalyzeReplaceAndTokenize()
    {
        var result = PlaygroundEngine.Run(
            PlaygroundProfile.XPath,
            @"([a-z]+)=([0-9]+)",
            "a=1, b=2",
            "[$1:$2]",
            new PlaygroundOptions(),
            PlaygroundView.Split);

        Assert.Null(result.Error);
        Assert.Equal(2, result.Matches.Count);
        Assert.Equal("[a:1], [b:2]", result.ReplacementOutput);
        Assert.NotNull(result.AnalyzeItems);
        Assert.NotEmpty(result.AnalyzeItems);
        Assert.NotNull(result.SplitItems);
        Assert.Equal(3, result.SplitItems.Count);
    }

    [Fact]
    public void DotNetProfileSupportsMatchingReplaceSplitAndNonBacktracking()
    {
        var opts = new PlaygroundOptions { DotNetIgnoreCase = true, DotNetNonBacktracking = true };
        var result = PlaygroundEngine.Run(
            PlaygroundProfile.DotNet,
            @"(?<word>[a-z]+)-(?<num>\d+)",
            "Alpha-10 Beta-20",
            "${num}:${word}",
            opts,
            PlaygroundView.Split);

        Assert.Null(result.Error);
        Assert.Equal(2, result.Matches.Count);
        Assert.Equal("10:Alpha 20:Beta", result.ReplacementOutput);
        Assert.NotNull(result.SplitItems);
        Assert.Contains("word (#1)", result.NamedGroups);
    }

    [Fact]
    public void SyntaxErrorsProduceStructuredDiagnostics()
    {
        foreach (var profile in Enum.GetValues<PlaygroundProfile>())
        {
            var result = PlaygroundEngine.Run(profile, "[unclosed", "abc", "", new PlaygroundOptions(), PlaygroundView.Matches);
            Assert.NotNull(result.Error);
            Assert.False(string.IsNullOrWhiteSpace(result.Error.Code));
        }
    }

    [Fact]
    public void SubjectHighlightingEscapesHtmlAndMarksRanges()
    {
        var result = PlaygroundEngine.Run(
            PlaygroundProfile.EcmaScript,
            @"<[a-z]+>",
            "<b>hi</b>",
            "",
            new PlaygroundOptions { EcmaGlobal = true },
            PlaygroundView.Matches);

        var html = PlaygroundHighlighter.HighlightSubject("<b>hi</b>", result.Matches);
        Assert.Contains("&lt;b&gt;", html, StringComparison.Ordinal);
        Assert.Contains("<mark class=\"m m-0\"", html, StringComparison.Ordinal);
    }
}
