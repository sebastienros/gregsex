#if !GREGSEX_NETSTANDARD_ASSET
using System.Buffers;
#endif
using GregsEx.Execution.Backtracking;
using Xunit;

namespace GregsEx.Tests.Execution.Backtracking;

// The two scans a long ECMAScript search spends its time in: the line-terminator search that ends a . run, and the
// unanchored literal plan with its rare-character pre-pass. Each is checked against a naive search over generated
// subjects that cross every switch between their tiers.
public sealed class EcmaScanTests
{
#if !GREGSEX_NETSTANDARD_ASSET
    // The netstandard2.0 asset holds its own polyfilled SearchValues type; there the scans are checked through matching.
    private static readonly SearchValues<char> LineTerminators = SearchValues.Create("\n\r\u2028\u2029");
#endif

    // A unit of each kind the line-terminator search treats differently: plain ASCII and Latin-1 (never a hit), the
    // bounds of the narrow and wide ranges, a tab (a false hit in both), a unit from 0xFF to 0x2027 (widens the narrow
    // range), one past 0x2029 (a false hit in both) and the four line terminators.
    private static readonly char[] LineUnits =
        ['a', 'z', '\u00E9', '\u000E', '\u00FE', '\t', '\u0000', '\u00FF', '\u2019', '\u2027', '\u202A', '\u4E2D', '\n', '\r', '\u2028', '\u2029'];

#if !GREGSEX_NETSTANDARD_ASSET
    [Theory]
    [InlineData("", -1)]
    [InlineData("abc", -1)]
    [InlineData("ab\ncd", 2)]
    [InlineData("\r", 0)]
    [InlineData("\u00E9\u00FE\u000E\u2027\u2029", 4)]
    // A unit past the narrow range widens it; the terminator after it is still found.
    [InlineData("\u2019\u2019\u2019abc\u2028", 6)]
    [InlineData("\u00FF\n", 1)]
    // More than eight false hits fall back to the exact search.
    [InlineData("\t\t\t\t\t\t\t\t\t\t\u4E2D\u4E2D\u2029", 12)]
    public void FindsTheFirstLineTerminator(string input, int expected)
    {
        Assert.Equal(expected, EcmaFastSet.IndexOfLineTerminator(input, LineTerminators));
        // The same subject past every vector width the search may use.
        var padded = new string('x', 200) + input;
        Assert.Equal(expected < 0 ? -1 : expected + 200, EcmaFastSet.IndexOfLineTerminator(padded, LineTerminators));
    }

    [Fact]
    public void LineTerminatorSearchMatchesANaiveSearch()
    {
        var random = new Random(20261208);
        var buffer = new char[4096];
        for (var round = 0; round < 4000; round++)
        {
            var length = random.Next(0, round % 4 == 0 ? buffer.Length : 300);
            FillLine(random, buffer.AsSpan(0, length));
            var span = buffer.AsSpan(0, length);
            Assert.Equal(span.IndexOfAny(LineTerminators), EcmaFastSet.IndexOfLineTerminator(span, LineTerminators));
        }
    }
#endif

    // A . run ends at the first line terminator, which is what the search finds (the accelerated run and the
    // position matcher both end runs with it).
    [Fact]
    public void ADotRunEndsAtTheFirstLineTerminator()
    {
        var random = new Random(20261209);
        Assert.True(EcmaScriptMatcher.TryParse("a.*", new EcmaScriptProfile(EcmaScriptFlags.None), out var matcher, out var diagnostic),
            diagnostic.ToString());
        using (matcher)
        {
            var groups = new RegexCapture[1];
            var buffer = new char[4097];
            for (var round = 0; round < 2000; round++)
            {
                var length = random.Next(0, round % 4 == 0 ? buffer.Length - 1 : 300);
                FillLine(random, buffer.AsSpan(1, length));
                buffer[0] = 'a';
                var input = new string(buffer, 0, length + 1);
                var end = input.AsSpan(1).IndexOfAny("\n\r\u2028\u2029".AsSpan());
                Assert.Equal(RegexSearchStatus.Match, matcher!.Exec(input, groups, out var range));
                Assert.Equal(new RegexMatchRange(0, 1 + (end < 0 ? length : end)), range);
            }
        }
    }

    // Mostly plain letters, with each other kind at a density that varies by call, so subjects cross from the narrow
    // range to the wide one and to the exact fallback at varied offsets.
    private static void FillLine(Random random, Span<char> line)
    {
        var density = random.Next(1, 400);
        for (var i = 0; i < line.Length; i++)
        {
            line[i] = random.Next(density) == 0 ? LineUnits[random.Next(LineUnits.Length)] : (char)('a' + random.Next(26));
        }
    }

    [Theory]
    // j, the literal's rarest character in English text, is common in the subject (a false hit every few units), rare
    // (one every 300, past the pre-pass's density bail), or absent; z is absent from every subject.
    [InlineData("abcdefghij", 25)]
    [InlineData("abcdefghij", 300)]
    [InlineData("abcdefghij", 0)]
    [InlineData("abcdefghiz", 25)]
    [InlineData("xyzQuux", 7)]
    public void TheLiteralScanFindsWhatANaiveSearchFinds(string literal, int rareEvery)
    {
        var rare = literal.Contains('Q') ? 'Q' : 'j';
        var random = new Random(literal.Length * 1000 + rareEvery);
        Assert.True(EcmaScriptMatcher.TryParse(literal, new EcmaScriptProfile(EcmaScriptFlags.Global), out var matcher, out var diagnostic),
            diagnostic.ToString());
        using (matcher)
        {
            var groups = new RegexCapture[1];
            for (var round = 0; round < 400; round++)
            {
                var chars = new char[random.Next(60, round % 8 == 0 ? 6000 : 1200)];
                for (var i = 0; i < chars.Length; i++)
                {
                    // Letters other than the rare one and z, with the rare one at the round's spacing.
                    var c = (char)('a' + random.Next(24));
                    chars[i] = rareEvery > 0 && random.Next(rareEvery) == 0 ? rare : c >= rare ? (char)(c + 1) : c;
                }

                // A first false hit one unit before, or exactly at, the density bail's distance from the probe's start.
                if (round % 5 == 1 && chars.Length > 300)
                {
                    chars[255 + Math.Max(0, literal.IndexOf(rare)) + round % 2] = rare;
                }

                if (round % 3 != 0)
                {
                    literal.AsSpan().CopyTo(chars.AsSpan(random.Next(chars.Length - literal.Length + 1)));
                }

                var input = new string(chars);
                var start = round % 4 == 0 ? random.Next(input.Length) : 0;
                matcher!.LastIndex = start;
                var status = matcher.Exec(input, groups, out var range);
                var expected = input.IndexOf(literal, start, StringComparison.Ordinal);
                Assert.Equal(expected < 0 ? RegexSearchStatus.NoMatch : RegexSearchStatus.Match, status);
                if (expected >= 0)
                {
                    Assert.Equal(new RegexMatchRange(expected, literal.Length), range);
                }
            }
        }
    }
}
