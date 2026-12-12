using Xunit;

namespace GregsEx.Tests.Execution.Backtracking;

public sealed class RequiredLiteralTests
{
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
