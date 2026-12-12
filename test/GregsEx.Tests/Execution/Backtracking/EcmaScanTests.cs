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

    // Every hit offset with every remainder after it, so a hit falls in each lane of each vector width's unrolled loop,
    // overlapping tail and short-subject path (the subject can be shorter than one vector).
    [Theory]
    [InlineData("ab")]
    [InlineData("aBc")]
    [InlineData("a1b2c3")]
    [InlineData("abcdefghij")]
    public void TheLiteralScanFindsAHitAtEveryOffsetAndTailLength(string literal)
    {
        Assert.True(EcmaScriptMatcher.TryParse(literal, new EcmaScriptProfile(EcmaScriptFlags.Global), out var matcher, out var diagnostic),
            diagnostic.ToString());
        using (matcher)
        {
            var groups = new RegexCapture[1];
            foreach (var decoys in new[] { false, true })
            {
                for (var before = 0; before <= 100; before++)
                {
                    for (var after = 0; after <= 40; after++)
                    {
                        var chars = new char[before + literal.Length + after];
                        for (var i = 0; i < chars.Length; i++)
                        {
                            // Decoys are the literal's own units, alone and with a high byte set, which a scan that
                            // narrowed without saturating would take for hits.
                            chars[i] = !decoys || i % 3 == 0 ? '_'
                                : i % 3 == 1 ? literal[i % literal.Length]
                                : (char)(literal[i % literal.Length] | 0x100);
                        }

                        var miss = new string(chars);
                        literal.AsSpan().CopyTo(chars.AsSpan(before));
                        foreach (var input in new[] { new string(chars), miss })
                        {
                            matcher!.LastIndex = 0;
                            var status = matcher.Exec(input, groups, out var range);
                            var expected = input.IndexOf(literal, StringComparison.Ordinal);
                            Assert.Equal(expected < 0 ? RegexSearchStatus.NoMatch : RegexSearchStatus.Match, status);
                            if (expected >= 0)
                            {
                                Assert.Equal(new RegexMatchRange(expected, literal.Length), range);
                            }
                        }
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("ZZQ")]
    [InlineData("ab")]
    [InlineData("aBc")]
    [InlineData("AbCdEfGhIj")]
    [InlineData("z")]
    [InlineData("a1b2c3")]
    [InlineData("aaaaaaaaaa")]
    public void IgnoreCaseLiteralScanMatchesNaiveAcrossAllAlignmentsAndUnicodeEdgeCases(string literal)
    {
        Assert.True(EcmaScriptMatcher.TryParse(literal, new EcmaScriptProfile(EcmaScriptFlags.IgnoreCase | EcmaScriptFlags.Global), out var matcher, out var diagnostic),
            diagnostic.ToString());
        using (matcher)
        {
            var groups = new RegexCapture[1];
            // Test every hit offset from 0 to 160 across scalar (<15), SSE2 (15..30), AVX2 tail (31..62),
            // AVX2 Phase 1 (1-anchor), and AVX2 Phase 2 (2-anchor after >= 6 false positives).
            for (var hitPos = 0; hitPos <= 160; hitPos++)
            {
                var len = hitPos + literal.Length + (hitPos % 37);
                var chars = new char[len];
                for (var i = 0; i < len; i++)
                {
                    // Mix high-bit UTF-16, saturation edge cases (\u0000, \u015A = 'Z'|0x100, \u8000, \uFFFF), and frequent primary anchor false positives.
                    chars[i] = (i % 13) switch
                    {
                        0 => '\u0000',
                        1 => '\u015A',
                        2 => '\u8000',
                        3 => '\uFFFF',
                        4 => (char)(literal[0] ^ 0x20),
                        _ => 'y'
                    };
                }

                // Flip case on alternating characters of the inserted match.
                for (var k = 0; k < literal.Length; k++)
                {
                    var ch = literal[k];
                    chars[hitPos + k] = char.IsAsciiLetter(ch) && ((hitPos + k) & 1) != 0 ? (char)(ch ^ 0x20) : ch;
                }

                var input = new string(chars);
                matcher!.LastIndex = 0;
                var status = matcher.Exec(input, groups, out var range);
                var expected = input.IndexOf(literal, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(expected < 0 ? RegexSearchStatus.NoMatch : RegexSearchStatus.Match, status);
                if (expected >= 0)
                {
                    Assert.Equal(new RegexMatchRange(expected, literal.Length), range);
                }
            }

            // Also verify no false match on high-UTF16 chars sharing low byte with ASCII target.
            var trap = new string('\u017A', 120) + new string('\u0151', 120) + new string('\u805A', 120);
            matcher!.LastIndex = 0;
            Assert.Equal(RegexSearchStatus.NoMatch, matcher.Exec(trap, groups, out _));
        }
    }

    [Theory]
    [InlineData("k", "\u212A", true)]
    [InlineData("K", "\u212A", true)]
    [InlineData("s", "\u017F", true)]
    [InlineData("S", "\u017F", true)]
    [InlineData("abk", "xxab\u212Ayy", true)]
    [InlineData("abs", "xxab\u017Fyy", true)]
    [InlineData("k", "\u212A", false)]
    [InlineData("s", "\u017F", false)]
    public void UnicodeIgnoreCaseKelvinAndLongSFoldingPreserved(string pattern, string input, bool unicodeFlag)
    {
        var flags = EcmaScriptFlags.IgnoreCase | (unicodeFlag ? EcmaScriptFlags.Unicode : EcmaScriptFlags.None);
        Assert.True(EcmaScriptMatcher.TryParse(pattern, new EcmaScriptProfile(flags), out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            var expected = unicodeFlag ? RegexSearchStatus.Match : RegexSearchStatus.NoMatch;
            Assert.Equal(expected, matcher!.Test(input));
        }
    }

    [Theory]
    [InlineData("agggtaaa|tttaccct", "xxxAGGGtaaaYYYtttACCct", 2)]
    [InlineData("[cgt]gggtaaa|tttaccc[acg]", "cGGGtaaa_TTTACCCg_agggtaaa", 2)]
    [InlineData("a[act]ggtaaa|tttacc[agt]t", "atggtaaa_tttaccgt_abggtaaa", 2)]
    [InlineData("foo|foobar|bar", "xxfoobar yybar", 3)]
    [InlineData("foobar|foo", "xxfoobar", 1)]
    public void LiteralAlternationWithIgnoreCaseAndClassesMatchesExpected(string pattern, string input, int expectedCount)
    {
        Assert.True(EcmaScriptMatcher.TryParse(pattern, new EcmaScriptProfile(EcmaScriptFlags.IgnoreCase | EcmaScriptFlags.Global), out var matcher, out var diagnostic),
            diagnostic.ToString());
        using (matcher)
        {
            var groups = new RegexCapture[1];
            var count = 0;
            matcher!.LastIndex = 0;
            while (matcher.Exec(input, groups, out _) == RegexSearchStatus.Match)
            {
                count++;
            }

            Assert.Equal(expectedCount, count);
        }
    }

    [Fact]
    public void BareSingleSetMatchesAsciiAndAstralCodePoints()
    {
        Assert.True(EcmaScriptMatcher.TryParse("[aeiou]", new EcmaScriptProfile(EcmaScriptFlags.Global), out var vowelMatcher, out _));
        using (vowelMatcher)
        {
            var groups = new RegexCapture[1];
            var count = 0;
            vowelMatcher!.LastIndex = 0;
            while (vowelMatcher.Exec("bcdfaeiouxz", groups, out _) == RegexSearchStatus.Match)
            {
                count++;
            }

            Assert.Equal(5, count);
        }

        Assert.True(EcmaScriptMatcher.TryParse("\\p{Emoji}", new EcmaScriptProfile(EcmaScriptFlags.Unicode | EcmaScriptFlags.Global), out var emojiMatcher, out _));
        using (emojiMatcher)
        {
            var groups = new RegexCapture[1];
            emojiMatcher!.LastIndex = 0;
            Assert.Equal(RegexSearchStatus.Match, emojiMatcher.Exec("ab\U0001F600cd", groups, out var range));
            Assert.Equal(new RegexMatchRange(2, 2), range);
        }
    }

#if !GREGSEX_NETSTANDARD_ASSET
    [Theory]
    [InlineData(@"^[a-zA-Z0-9\-\._]+@[a-zA-Z0-9\-_]+(\.?[a-zA-Z0-9\-_]*)\.[a-zA-Z]{2,3}$")]
    [InlineData(@"a.*a")]
    [InlineData(@"a.*(b|c)")]
    [InlineData(@"^a.*$")]
    [InlineData(@"^$")]
    [InlineData(@"^a*$")]
    [InlineData(@"a|$")]
    [InlineData(@"foo.*bar")]
    [InlineData(@"^(a+)+b$")]
    [InlineData(@"^(?:a|aa)+b$")]
    [InlineData(@"^a|^b")]
    [InlineData(@"[a-z]+@[a-z]+\.[a-z]{2,3}")]
    [InlineData(@"(?:ab|a)+c")]
    public void HostSizedDfaAndCountedGiveBackMatchReferenceVm(string pattern)
    {
        var profile = new EcmaScriptProfile(EcmaScriptFlags.None);
        var budget = new GregsEx.Contracts.CompileBudget(new RegexCompileLimits());
        Assert.True(GregsEx.Flavors.EcmaScript.Unicode.EcmaUnicodeData.TryCreate(ref budget, out var unicode, out _));
        Assert.True(new GregsEx.Flavors.EcmaScript.Parsing.EcmaCompiler().TryCompile(pattern, profile, unicode!, ref budget, out var program, out var diag), diag.ToString());
        var executor = new EcmaExecutor(program!, unicode!.CaseTables, program!.NodeArray, 64);

        string[] subjects =
        [
            "",
            "a",
            "b",
            "ab",
            "aa",
            "aab",
            "aaaaaaaaaab",
            "aaaaaaaaaabb",
            "user@mac.com",
            "user(at)mac.com",
            "a.b_c-1@sub.mac.org",
            "a@b.c",
            "a@b.comm",
            "a" + new string('x', 200) + "a" + new string('y', 50),
            "a" + new string('x', 100) + "\nb" + new string('x', 100) + "a",
            "a" + new string('x', 100) + "\u2028" + "a",
            "a" + new string('x', 100) + "\u2029" + "b",
            "a\u00E9\u4E2Da",
            "zzfoo" + new string('m', 120) + "barzz",
            "zzfoo" + new string('m', 120) + "\nbarzz",
            "ababaabac",
            "ababaabad"
        ];

        var cap = executor.GetRequiredCapacity(GregsEx.Contracts.SearchOperation.Captures, 2048);
        var states = new int[cap.StateSlots];
        var captures = new int[cap.CaptureSlots];
        var scratch = new int[cap.ScratchSlots];
        var buffers = new GregsEx.Contracts.WorkspaceBuffers(states, captures, scratch);
        var vmGroups = new RegexCapture[program.GroupCount];
        var fastGroups = new RegexCapture[program.GroupCount];
        var matchLimits = new RegexMatchLimits(1_000_000, 1 << 20);

        foreach (var subject in subjects)
        {
            var starts = subject.Length == 0 ? [0] : new[] { 0, Math.Min(1, subject.Length), Math.Min(3, subject.Length), subject.Length };
            foreach (var start in starts)
            {
                foreach (var sticky in new[] { false, true })
                {
                    foreach (var op in new[] { GregsEx.Contracts.SearchOperation.Boolean, GregsEx.Contracts.SearchOperation.Range, GregsEx.Contracts.SearchOperation.Captures })
                    {
                        var vmState = new GregsEx.Contracts.RunState(buffers, matchLimits);
                        var vmStatus = executor.Search(subject, start, sticky, GregsEx.Contracts.EcmaScript.EcmaStartPolicy.BuiltinLastIndex, op, ref vmState, vmGroups, out var vmMatch);
                        if (vmStatus == RegexSearchStatus.LimitExceeded)
                        {
                            // Catastrophic pattern hit VM budget; DFA solving it in linear time is valid.
                            continue;
                        }

                        var fastState = new GregsEx.Contracts.RunState(buffers, matchLimits);
                        var fastStatus = executor.SearchPrevalidated(subject, start, sticky, op, 2048, ref fastState, fastGroups, out var fastMatch, hostSized: true);

                        Assert.Equal(vmStatus, fastStatus);
                        if (vmStatus == RegexSearchStatus.Match && op != GregsEx.Contracts.SearchOperation.Boolean)
                        {
                            Assert.Equal(vmMatch, fastMatch);
                            if (op == GregsEx.Contracts.SearchOperation.Captures)
                            {
                                Assert.Equal(vmGroups, fastGroups);
                            }
                        }
                    }
                }
            }
        }
    }
#endif
}

