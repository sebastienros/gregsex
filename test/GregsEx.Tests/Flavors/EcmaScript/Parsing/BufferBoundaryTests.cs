using Xunit;

namespace GregsEx.Tests.Flavors.EcmaScript.Parsing;

// https://github.com/tc39/proposal-regexp-buffer-boundaries
public sealed class BufferBoundaryTests
{
    private static readonly EcmaScriptFlags[] UnicodeModes = [EcmaScriptFlags.Unicode, EcmaScriptFlags.UnicodeSets];

    private static EcmaScriptProfile Profile(EcmaScriptFlags flags)
        => new(flags, UnicodeVersion.Unicode16_0, EcmaScriptProposals.BufferBoundaries);

    private static RegexPattern Interpreted(string pattern, EcmaScriptProfile profile)
        => RegexPattern.Parse(pattern, profile, new RegexCompileOptions(RegexInputKind.Utf16, RegexExecutionMode.Interpreted));

    private static void Rejects(string pattern, EcmaScriptProfile profile)
    {
        Assert.False(RegexPattern.TryParse(pattern, profile, out _, out var diagnostic), pattern);
        Assert.Equal(RegexDiagnosticCode.InvalidSyntax, diagnostic.Code);
    }

    [Fact]
    public void TheEditionProfileIsUnchangedUnlessTheProposalIsSelected()
    {
        Assert.Equal(EcmaScriptProposals.None, new EcmaScriptProfile().Proposals);
        Assert.Equal(EcmaScriptProposals.None, new EcmaScriptProfile(EcmaScriptFlags.Unicode).Proposals);
        Assert.Equal(EcmaScriptProposals.None, new EcmaScriptProfile(EcmaScriptFlags.Unicode, UnicodeVersion.Unicode17_0).Proposals);
        Assert.Equal(EcmaScriptProposals.None, RegexProfiles.EcmaScriptUnicodeSets.Proposals);
        Assert.Equal("EcmaScript2025", new EcmaScriptProfile(EcmaScriptFlags.Unicode).Id);
        Assert.Equal("EcmaScript2025+BufferBoundaries", Profile(EcmaScriptFlags.Unicode).Id);
        Assert.Throws<ArgumentOutOfRangeException>("proposals",
            () => new EcmaScriptProfile(EcmaScriptFlags.Unicode, UnicodeVersion.Unicode16_0, (EcmaScriptProposals)2));
        foreach (var mode in UnicodeModes)
        {
            foreach (var pattern in new[] { @"\A", @"\z", @"\Z" })
            {
                Rejects(pattern, new EcmaScriptProfile(mode));
                Assert.True(RegexPattern.TryParse(pattern, Profile(mode), out _, out var diagnostic), diagnostic.ToString());
            }
        }
    }

    [Theory]
    [InlineData(@"\A*")]
    [InlineData(@"\z+")]
    [InlineData(@"\Z?")]
    [InlineData(@"\Z??")]
    [InlineData(@"\A{1}")]
    [InlineData(@"[\A]")]
    [InlineData(@"[^\z]")]
    [InlineData(@"[a-\Z]")]
    public void AQuantifierOrAClassIsAnEarlyError(string pattern)
    {
        foreach (var mode in UnicodeModes)
        {
            Rejects(pattern, Profile(mode));
        }
    }

    [Fact]
    public void LegacyModeKeepsTheIdentityEscapes()
    {
        using var workspace = RegexPattern.Parse(@"\A+[\z]\Z", Profile(EcmaScriptFlags.None)).CreateWorkspace();
        Assert.Equal(RegexSearchStatus.Match, workspace.Find("xAAzZ", 0, out var range));
        Assert.Equal(new RegexMatchRange(1, 4), range);
    }

    [Theory]
    [InlineData(@"\Aa", "a\na", 0, 0)]
    [InlineData(@"\Aa", "a\na", 1, -1)]
    [InlineData(@"\Ab", "a\nb", 0, -1)]
    [InlineData(@"a\z", "a\nb", 0, -1)]
    [InlineData(@"b\z", "a\nb", 0, 2)]
    [InlineData(@"b\z", "a\nb\n", 0, -1)]
    [InlineData(@"a\Z", "a", 0, 0)]
    [InlineData(@"a\Z", "a\n", 0, 0)]
    [InlineData(@"a\Z", "a\r", 0, 0)]
    [InlineData(@"a\Z", "a\r\n", 0, 0)]
    [InlineData(@"a\Z", "a\u2028", 0, 0)]
    [InlineData(@"a\Z", "a\u2029", 0, 0)]
    [InlineData(@"a\Z", "a\n\n", 0, -1)]
    [InlineData(@"a\Z", "a\n\r", 0, -1)]
    [InlineData(@"a\Z", "a\u0085", 0, -1)]
    [InlineData(@"a\Z", "a\nb", 0, -1)]
    [InlineData(@"\A\Z", "", 0, 0)]
    public void TheMultilineFlagDoesNotMoveThem(string pattern, string input, int start, int expected)
    {
        foreach (var mode in UnicodeModes)
        {
            using var workspace = RegexPattern.Parse(pattern, Profile(mode | EcmaScriptFlags.Multiline)).CreateWorkspace();
            Assert.Equal(expected < 0 ? RegexSearchStatus.NoMatch : RegexSearchStatus.Match, workspace.Find(input, start, out var range));
            Assert.Equal(expected < 0 ? 0 : expected, range.Index);
        }
    }

    // The proposal defines each assertion through edition 16 syntax, which is the oracle here.
    [Theory]
    [InlineData(@"\A", "(?-m:^)")]
    [InlineData(@"\z", "(?-m:$)")]
    [InlineData(@"\Z", @"(?=(?:\r\n|[\n\r\u2028\u2029])?(?-m:$))")]
    public void EveryExecutionPathAgreesWithTheDefinition(string assertion, string definition)
    {
        string[] shapes =
        [
            "{0}", "a{0}", "{0}a", "{0}.*", "[ab]+{0}", "(a|b)*{0}", "{0}(a|ab)", "(?<={0})b", "(?<=a{0})", "(?!{0}).", "(?<!{0})b",
            "(?:{0}|.)+", @"\s*{0}", "(?m:{0}a)", "(?s:.+){0}", "(?:{0}a|b{0})", "({0})?b",
        ];
        string[] inputs =
        [
            "", "a", "b", "ab", "aab", "a\n", "a\r", "a\r\n", "a\n\r", "a\n\n", "\r\n", "\n", "\na", "a\nb", "b\u2028", "b\u2029", "a\u0085",
            "ab\r\nab\r\n", "\uD83D\uDE00\n", "a\uD83D",
        ];
        var kernels = 0;
        foreach (var mode in UnicodeModes)
        {
            foreach (var flags in new[] { mode, mode | EcmaScriptFlags.Multiline, mode | EcmaScriptFlags.IgnoreCase | EcmaScriptFlags.DotAll })
            {
                foreach (var shape in shapes)
                {
                    var source = shape.Replace("{0}", assertion, StringComparison.Ordinal);
                    var interpreted = Interpreted(source, Profile(flags));
                    List<RegexPattern> patterns = [interpreted, RegexPattern.Parse(source, Profile(flags))];
                    try
                    {
                        patterns.Add(interpreted.WithInterpretedKernels());
                        kernels++;
                    }
                    catch (NotSupportedException)
                    {
                        // The planner declines this shape.
                    }

                    var oracle = Interpreted(shape.Replace("{0}", definition, StringComparison.Ordinal), new EcmaScriptProfile(flags));
                    using var expected = oracle.CreateWorkspace();
                    foreach (var pattern in patterns)
                    {
                        using var actual = pattern.CreateWorkspace();
                        var expectedGroups = new RegexCapture[oracle.GroupCount];
                        var actualGroups = new RegexCapture[pattern.GroupCount];
                        foreach (var input in inputs)
                        {
                            for (var start = 0; start <= input.Length; start++)
                            {
                                var status = expected.FindCaptures(input, start, expectedGroups, out var expectedRange);
                                Assert.Equal(status, actual.FindCaptures(input, start, actualGroups, out var actualRange));
                                Assert.Equal(expectedRange, actualRange);
                                Assert.Equal(expectedGroups, actualGroups);
                                Assert.Equal(status, actual.IsMatch(input, start));
                            }
                        }
                    }
                }
            }
        }

        Assert.True(kernels > 0, "no shape reached the kernels");
    }
}
