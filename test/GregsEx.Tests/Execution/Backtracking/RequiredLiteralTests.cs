using Xunit;

namespace GregsEx.Tests.Execution.Backtracking;

public sealed class RequiredLiteralTests
{
    [Theory]
    [InlineData("([a-z]{1,3}):(?=[0-9])", "z:::abc:1", 1, 4, 3, 4)]
    [InlineData("([a-z]{2,3}):(?=[0-9])", "a:b::ab:1", 0, 5, 2, 3)]
    [InlineData("([a-z]{2}):(?=[0-9])", "a:abc:1", 0, 3, 2, 3)]
    [InlineData("([a-z]{1,3}?):(?=[0-9])", "abc:xabc:1", 0, 5, 3, 4)]
    [InlineData("([a-z]{1,3})(?=:)", "abc:", 1, 1, 2, 2)]
    [InlineData("([ab]{2,3})a(?=!)", "aaaa!", 0, 0, 3, 4)]
    [InlineData("([^:]{1,3}):(?=!)", "::\U0001F438:!", 0, 2, 2, 3)]
    [InlineData("((?i:[a-z]{1,3}))A(?=!)", "AAAA!", 0, 0, 3, 4)]
    [InlineData("([a-y]{2,3})aaa(?=a)", "zzaaaaaa", 0, 2, 2, 5)]
    [InlineData("([ab]{1,3})aa(?=a)", "aaaaaa", 0, 0, 3, 5)]
    [InlineData("([ab]{1,3}?)aa(?=a)", "aaaaaa", 0, 0, 1, 3)]
    [InlineData("([ab]{1,3})aa(?=a)", "aaaaaa", 2, 2, 1, 3)]
    [InlineData("([a-y]{1,3})needle(?=!)", "zzzneedle!abcneedle!", 0, 10, 3, 9)]
    [InlineData("([a-y]{2,3})needle(?=!)", "azcneedle!wxyneedle!", 0, 10, 3, 9)]
    [InlineData("([a-y]{1,3})(?=needle)", "zzabcneedle", 0, 2, 3, 3)]
    [InlineData("([a-y]{1,3})needle(?=!)", "abcneedle!", 1, 1, 2, 8)]
    [InlineData("([a-y]{1,3})[0-9]needle(?=!)", "abc0needle!", 0, 0, 3, 10)]
    [InlineData("([a-y]{1,3})xy(?=Z)Zneedle", "abcxyZneedle", 0, 0, 3, 12)]
    [InlineData("([a-y]{0,3})needle(?=!)", "zneedle!", 0, 1, 0, 6)]
    [InlineData("((?i:[a-c]{1,3}))needle(?=!)", "ABcneedle!", 0, 0, 3, 9)]
    [InlineData("([^z]{1,3})needle(?=!)", "z\u0100\U0001F438needle!", 0, 1, 3, 9)]
    public void ClassPrefixKeepsLeftmostStartAndMatcherPriority(string pattern, string input, int start,
        int index, int captureLength, int length)
    {
        Assert.True(EcmaScriptMatcher.TryParse(pattern, new EcmaScriptProfile(EcmaScriptFlags.Global),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            matcher!.LastIndex = start;
            var groups = new RegexCapture[2];
            Assert.Equal(RegexSearchStatus.Match, matcher.Exec(input, groups, out var match));
            Assert.Equal(new RegexMatchRange(index, length), match);
            Assert.Equal(new RegexCapture(true, index, captureLength), groups[1]);
            Assert.Equal(index + length, matcher.LastIndex);
        }
    }

    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    public void ClassPrefixBoundAndFallbackPreserveTheEntireCapture(int maximum)
    {
        var pattern = "([a-y]{1," + maximum + "})needle(?=!)";
        Assert.True(EcmaScriptMatcher.TryParse(pattern, new EcmaScriptProfile(EcmaScriptFlags.None),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            var groups = new RegexCapture[2];
            Assert.Equal(RegexSearchStatus.Match, matcher!.Exec(new string('a', 40) + "needle!", groups, out _));
            Assert.Equal(new RegexCapture(true, 40 - maximum, maximum), groups[1]);
        }
    }

    [Theory]
    [InlineData("([a-y]{3})needle(?=!)")]
    [InlineData("([a-y]{2,3})needle(?=!)")]
    public void RejectedClassPrefixesChargeWorkAndAllowReuse(string pattern)
    {
        Assert.True(EcmaScriptMatcher.TryParse(pattern, new EcmaScriptProfile(EcmaScriptFlags.None),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            var input = string.Concat(Enumerable.Repeat("azcneedle!", 820));
            var groups = new RegexCapture[2];
            Assert.Equal(RegexSearchStatus.LimitExceeded, matcher!.Exec(input, groups, out _,
                new RegexMatchOptions { Limits = new RegexMatchLimits(maxWork: 1024) }));
            var options = new RegexMatchOptions { Limits = new RegexMatchLimits(maxWork: 20000) };
            Assert.Equal(RegexSearchStatus.NoMatch, matcher.Exec(input, groups, out _, options));
            Assert.Equal(RegexSearchStatus.Match, matcher.Exec(input + "abcneedle!", groups, out var match, options));
            Assert.Equal(new RegexMatchRange(input.Length, 9), match);
        }
    }

    [Theory]
    [InlineData("ab(?=cd)", "abceabcd", 4, 2)]
    [InlineData("ab(?=cd)c", "abceabcd", 4, 3)]
    [InlineData("ab(?=cd)(?=c)cd", "abcd", 0, 4)]
    [InlineData("ab(?=cd)xyz", "abcdxyz", -1, 0)]
    [InlineData("ab(?=cd[xy])cdx", "abcdyabcdx", 5, 5)]
    [InlineData("ab(?=cd|xy)", "abxy", 0, 2)]
    [InlineData("ab(?!cd)", "abcdabxy", 4, 2)]
    [InlineData("ab(?=(?i:cd))", "abCD", 0, 2)]
    [InlineData("(?=abc)", "aabc", 1, 0)]
    [InlineData("(?=ab)abcde", "xababcde", 3, 5)]
    [InlineData("ab(?=cd)", "abc", -1, 0)]
    [InlineData("[a-z](?=abc)", "xaababc", 3, 1)]
    public void LookaheadFiltersWithoutConsuming(string pattern, string input, int index, int length)
    {
        Assert.True(EcmaScriptMatcher.TryParse(pattern, new EcmaScriptProfile(EcmaScriptFlags.Global),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            var groups = new RegexCapture[1];
            var status = matcher!.Exec(input, groups, out var match);
            Assert.Equal(index < 0 ? RegexSearchStatus.NoMatch : RegexSearchStatus.Match, status);
            Assert.Equal(index < 0 ? 0 : index + length, matcher.LastIndex);
            if (index >= 0)
            {
                Assert.Equal(new RegexMatchRange(index, length), match);
                Assert.Equal(new RegexCapture(true, index, length), groups[0]);
            }
        }
    }

    [Theory]
    [InlineData("^([a-y]{3})needle(?=!)", EcmaScriptFlags.None, 0)]
    [InlineData("([a-y]{3})needle(?=!)", EcmaScriptFlags.Sticky, 2)]
    public void SingleStartChecksOnlyTheProvenOffset(string pattern, EcmaScriptFlags flags, int start)
    {
        Assert.True(EcmaScriptMatcher.TryParse(pattern, new EcmaScriptProfile(flags),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            var options = new RegexMatchOptions { Limits = new RegexMatchLimits(maxWork: 1024) };
            matcher!.LastIndex = start;
            Assert.Equal(RegexSearchStatus.NoMatch, matcher.Test(new string('a', 65536), options));
            matcher.LastIndex = start;
            var input = new string('z', start) + "abcneedle!";
            var groups = new RegexCapture[2];
            Assert.Equal(RegexSearchStatus.Match, matcher.Exec(input, groups, out var match, options));
            Assert.Equal(new RegexMatchRange(start, 9), match);
            Assert.Equal(new RegexCapture(true, start, 3), groups[1]);
        }
    }

    [Fact]
    public void DelimiterScansChargeSkippedUnitsAndAllowReuse()
    {
        Assert.True(EcmaScriptMatcher.TryParse("([a-z]{1,3}):(?=[0-9])", new EcmaScriptProfile(EcmaScriptFlags.None),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            var options = new RegexMatchOptions { Limits = new RegexMatchLimits(maxWork: 1024) };
            foreach (var prefix in new[] { new string(':', 4096), new string('a', 4096) })
            {
                Assert.Equal(RegexSearchStatus.LimitExceeded, matcher!.Test(prefix + "abc:1", options));
                Assert.Equal(RegexSearchStatus.NoMatch, matcher.Test(prefix));
                Assert.Equal(RegexSearchStatus.Match, matcher.Test(prefix + "abc:1"));
            }
        }
    }

    [Theory]
    [InlineData("([a-z]{1,3}):(?=[0-9])", "abc:1", 5)]
    [InlineData("([a-z]{1,3})needle(?=!)", "abcneedle!", 10)]
    [InlineData("([a-z]{1,3})(?=:)", "abc:", 4)]
    public void StickyBoundedPrefixChecksOnlyLegalOffsets(string pattern, string hit, int end)
    {
        Assert.True(EcmaScriptMatcher.TryParse(pattern, new EcmaScriptProfile(EcmaScriptFlags.Sticky),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            var options = new RegexMatchOptions { Limits = new RegexMatchLimits(maxWork: 1024) };
            matcher!.LastIndex = 1;
            Assert.Equal(RegexSearchStatus.NoMatch, matcher.Test(new string('a', 65536) + hit, options));
            Assert.Equal(0, matcher.LastIndex);
            matcher.LastIndex = 1;
            Assert.Equal(RegexSearchStatus.Match, matcher.Test("!" + hit, options));
            Assert.Equal(end, matcher.LastIndex);
        }
    }

    [Fact]
    public void StickyVariableWidthUsesTheMinimumOnlyAsALowerBound()
    {
        Assert.True(EcmaScriptMatcher.TryParse("[a-y]{1,3}needle(?=!)", new EcmaScriptProfile(EcmaScriptFlags.Sticky),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            matcher!.LastIndex = 1;
            Assert.Equal(RegexSearchStatus.Match, matcher.Test("zabcneedle!"));
            Assert.Equal(10, matcher.LastIndex);
        }
    }

    [Fact]
    public void DenseFailedAssertionsStayWithinTheScanBudget()
    {
        Assert.True(EcmaScriptMatcher.TryParse("([a-y]{3})needle(?=!)", new EcmaScriptProfile(EcmaScriptFlags.Global),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            var input = string.Concat(Enumerable.Repeat("abcneedle?", 820)) + "wxyneedle!";
            var groups = new RegexCapture[2];
            Assert.Equal(RegexSearchStatus.Match, matcher!.Exec(input, groups, out var match,
                new RegexMatchOptions { Limits = new RegexMatchLimits(maxWork: 16384) }));
            Assert.Equal(new RegexMatchRange(8200, 9), match);
            Assert.Equal(new RegexCapture(true, 8200, 3), groups[1]);
            Assert.Equal(8209, matcher.LastIndex);
        }
    }

    [Theory]
    [InlineData("([a-y]{3})needle(?=!)", "abcneedle?wxyneedle!", 1, 10, 3)]
    [InlineData("([a-y]{3})needle(?=!)", "abcneedle!wxyneedle!", 1, 10, 3)]
    [InlineData("([a-y]{3})needle(?=!)", "abcneedle!", 2, -1, 0)]
    [InlineData("([a-y]{3})needle(?=!)", "ab", 0, -1, 0)]
    [InlineData("([a-y]{1,3})needle(?=!)", "zabcneedle!", 0, 1, 3)]
    [InlineData("([a-y]+)needle(?=!)", "zabcneedle!", 0, 1, 3)]
    [InlineData("([a-y])aaa(?=!)", "aaaaa!", 0, 1, 1)]
    [InlineData("(?<=x)([a-y])needle(?=!)", "zaneedle!xbneedle!", 0, 10, 1)]
    [InlineData("([a-y])ab[0-9]needle(?=!)", "zqab1needle!", 0, 1, 1)]
    [InlineData("([a-y])ab[0-9]cd(?=!)", "zqab1cd!", 0, 1, 1)]
    public void RetriesKeepTheLeftmostStartAndCapture(string pattern, string input, int start, int index, int length)
    {
        Assert.True(EcmaScriptMatcher.TryParse(pattern, new EcmaScriptProfile(EcmaScriptFlags.Global),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            matcher!.LastIndex = start;
            var groups = new RegexCapture[2];
            var status = matcher.Exec(input, groups, out var match);
            if (index < 0)
            {
                Assert.Equal(RegexSearchStatus.NoMatch, status);
                Assert.Equal(0, matcher.LastIndex);
                return;
            }

            Assert.Equal(RegexSearchStatus.Match, status);
            Assert.Equal(new RegexMatchRange(index, input.Length - 1 - index), match);
            Assert.Equal(new RegexCapture(true, index, length), groups[1]);
            Assert.Equal(input.Length - 1, matcher.LastIndex);
        }
    }

    [Theory]
    [InlineData(EcmaScriptFlags.Unicode, 0, 2)]
    [InlineData(EcmaScriptFlags.UnicodeSets, 0, 2)]
    [InlineData(EcmaScriptFlags.None, 1, 1)]
    public void DotWidthDependsOnUnicodeMode(EcmaScriptFlags flags, int index, int length)
    {
        Assert.True(EcmaScriptMatcher.TryParse("(.)needle(?=!)", new EcmaScriptProfile(flags),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            var groups = new RegexCapture[2];
            Assert.Equal(RegexSearchStatus.Match, matcher!.Exec("\U0001F438needle!", groups, out _));
            Assert.Equal(new RegexCapture(true, index, length), groups[1]);
        }
    }

    [Fact]
    public void StickyNeverScansAheadForAnotherStart()
    {
        Assert.True(EcmaScriptMatcher.TryParse("([a-y]{3})needle(?=!)", new EcmaScriptProfile(EcmaScriptFlags.Sticky),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            matcher!.LastIndex = 1;
            Assert.Equal(RegexSearchStatus.NoMatch, matcher.Test("zzabcneedle!"));
            Assert.Equal(0, matcher.LastIndex);
            matcher.LastIndex = 2;
            Assert.Equal(RegexSearchStatus.Match, matcher.Test("zzabcneedle!"));
            Assert.Equal(11, matcher.LastIndex);
        }
    }

    [Fact]
    public void SkipsAreChargedAndTheMatcherCanBeReused()
    {
        Assert.True(EcmaScriptMatcher.TryParse("([a-y]{3})needle(?=!)", new EcmaScriptProfile(EcmaScriptFlags.None),
            out var matcher, out var diagnostic), diagnostic.ToString());
        using (matcher)
        {
            var input = "abcneedle?" + new string('a', 8192) + "wxyneedle!";
            Assert.Equal(RegexSearchStatus.LimitExceeded, matcher!.Test(input,
                new RegexMatchOptions { Limits = new RegexMatchLimits(maxWork: 1024) }));
            Assert.Equal(RegexSearchStatus.Match, matcher.Test(input,
                new RegexMatchOptions { Limits = new RegexMatchLimits(maxWork: 16384) }));
        }
    }
}
