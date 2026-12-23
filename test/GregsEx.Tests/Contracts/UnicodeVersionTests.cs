using GregsEx.Contracts;
using GregsEx.Flavors.EcmaScript.Unicode;
using GregsEx.Flavors.XmlShared;
using Xunit;

namespace GregsEx.Tests.Contracts;

public class UnicodeVersionTests
{
    private const string SideticLetter = "\U00010940";

    // What a dataset added: a letter that opens a new script (and its block of the same name), an emoji, and a BMP
    // case pair whose capital is new.
    private sealed record Addition(UnicodeVersion Since, string Letter, string Script, string ShortScript, string Emoji, char Capital, char Small);

    private static readonly Addition[] Additions =
    [
        new(UnicodeVersion.Unicode17_0, SideticLetter, "Sidetic", "Sidt", "\U0001FAEA", '\uA7CE', '\uA7CF'),
        new(UnicodeVersion.Unicode18_0, "\U0003D000", "Seal", "Seal", "\U0001FACC", '\uA7DD', '\u0277')
    ];

    private static string UnicodeId(UnicodeVersion version) => $"Unicode-{(int)version / 100}.0.0";

    [Fact]
    public void DeploymentProbeExercisesGeneratedAndOrdinaryProfiles() => UnicodeVersionSmoke.Run();

    [Fact]
    public void DefaultsAndPresetsRemainUnicode16()
    {
        Assert.Equal(UnicodeVersion.Unicode16_0, new EcmaScriptProfile().UnicodeVersion);
        Assert.Equal(UnicodeVersion.Unicode16_0, new XsdProfile().UnicodeVersion);
        Assert.Equal(UnicodeVersion.Unicode16_0, new XPathProfile().UnicodeVersion);
        Assert.Equal(UnicodeVersion.Unicode16_0, RegexProfiles.EcmaScript.UnicodeVersion);
        Assert.Equal(UnicodeVersion.Unicode16_0, RegexProfiles.Xsd.UnicodeVersion);
        Assert.Equal(UnicodeVersion.Unicode16_0, RegexProfiles.XPath.UnicodeVersion);
        Assert.Equal("Unicode-16.0.0+Emoji-16.0", RegexProfiles.EcmaScript.DataId);
        Assert.Equal("Unicode-16.0.0+XML-1.0-5e", RegexProfiles.Xsd.DataId);
        Assert.Equal("PCRE2-10.46-Unicode16.0.0-b2bd4254", RegexProfiles.Pcre2Utf16.DataId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1750)]
    [InlineData(1900)]
    [InlineData(-1)]
    public void UndefinedVersionsAreArgumentErrors(int value)
    {
        var version = (UnicodeVersion)value;
        Assert.Throws<ArgumentOutOfRangeException>(() => new EcmaScriptProfile(unicodeVersion: version));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XsdProfile(version));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XPathProfile(unicodeVersion: version));
        Assert.Throws<ArgumentOutOfRangeException>(() => EcmaScriptProfile.TryParseFlags("!", out _, out _, version));
        Assert.Throws<ArgumentOutOfRangeException>(() => XPathProfile.TryParseFlags("!", out _, out _, version));
        Assert.Throws<ArgumentOutOfRangeException>(() => XsdFunctions.IsValid("a", "a", unicodeVersion: version));
        Assert.Throws<ArgumentOutOfRangeException>(() => XPathFunctions.Matches("a", "a", unicodeVersion: version));
    }

    [Theory]
    [InlineData(UnicodeVersion.Unicode16_0)]
    [InlineData(UnicodeVersion.Unicode17_0)]
    [InlineData(UnicodeVersion.Unicode18_0)]
    public void EcmaPropertiesEmojiIdentifiersAndNativeOffsetsUseTheSelectedVersion(UnicodeVersion version)
    {
        Assert.True(EcmaScriptProfile.TryParseFlags("v", out var profile, out _, version));
        Assert.Equal(version, profile!.UnicodeVersion);
        Assert.Equal($"{UnicodeId(version)}+Emoji-{(int)version / 100}.0", profile.DataId);
        var letters = RegexPattern.Parse(@"(\p{L})", profile);
        Assert.Same(profile, letters.Profile);
        using var workspace = letters.CreateWorkspace();
        foreach (var addition in Additions)
        {
            var added = version >= addition.Since;
            Assert.Equal(added ? RegexSearchStatus.Match : RegexSearchStatus.NoMatch,
                workspace.Find("1" + addition.Letter, 0, out var range));
            Assert.Equal(added ? new RegexMatchRange(1, 2) : default, range);
            Assert.Equal(!added, RegexPattern.Parse(@"\p{Cn}", profile).IsMatch(addition.Letter));
            Assert.Equal(added, RegexPattern.Parse(@"\p{RGI_Emoji}", profile).IsMatch(addition.Emoji));
            Assert.Equal(added, RegexPattern.TryParse("(?<" + addition.Letter + ">a)", profile, out _, out _));
            Assert.Equal(added, RegexPattern.TryParse(@"\p{sc=" + addition.Script + "}", profile, out var script, out _));
            if (added)
            {
                Assert.True(script!.IsMatch(addition.Letter));
                Assert.False(script.IsMatch("a"));
                Assert.True(RegexPattern.Parse(@"\p{scx=" + addition.ShortScript + "}", profile).IsMatch(addition.Letter));
            }
        }
    }

    [Theory]
    [InlineData(UnicodeVersion.Unicode16_0)]
    [InlineData(UnicodeVersion.Unicode17_0)]
    [InlineData(UnicodeVersion.Unicode18_0)]
    public void XmlCategoriesUseTheSelectedVersionInBothRepresentations(UnicodeVersion version)
    {
        RegexProfile[] profiles = [new XsdProfile(version), new XPathProfile(unicodeVersion: version)];
        foreach (var profile in profiles)
        {
            Assert.Equal($"{UnicodeId(version)}+XML-1.0-5e", profile.DataId);
            using var workspace = RegexPattern.Parse(@"(\p{L})", profile, new(RegexInputKind.Utf8)).CreateWorkspace();
            foreach (var addition in Additions)
            {
                var added = version >= addition.Since;
                Assert.Equal(added, RegexPattern.Parse(@"\p{L}", profile).IsMatch(addition.Letter));
                Assert.Equal(!added, RegexPattern.Parse(@"\p{Cn}", profile).IsMatch(addition.Letter));
                Assert.Equal(added ? RegexSearchStatus.Match : RegexSearchStatus.NoMatch,
                    workspace.Find(System.Text.Encoding.UTF8.GetBytes(addition.Letter), 0, out var range));
                Assert.Equal(added ? new RegexMatchRange(0, 4) : default, range);
            }
        }
    }

    [Fact]
    public void XmlBlocksKeepVersionedUnknownBlockRules()
    {
        foreach (var addition in Additions)
        {
            var before = addition.Since == UnicodeVersion.Unicode17_0 ? UnicodeVersion.Unicode16_0 : UnicodeVersion.Unicode17_0;
            var block = @"\p{Is" + addition.Script + "}";
            var oldXsd = RegexPattern.Parse(block, new XsdProfile(before));
            var newXsd = RegexPattern.Parse(block, new XsdProfile(addition.Since));
            Assert.True(oldXsd.IsMatch("a"));
            Assert.False(newXsd.IsMatch("a"));
            Assert.True(newXsd.IsMatch(addition.Letter));
            Assert.False(RegexPattern.TryParse(block, new XPathProfile(unicodeVersion: before), out _, out _));
            Assert.True(XPathFunctions.Matches(addition.Letter, block, unicodeVersion: addition.Since));
        }
    }

    [Theory]
    [InlineData(UnicodeVersion.Unicode16_0)]
    [InlineData(UnicodeVersion.Unicode17_0)]
    [InlineData(UnicodeVersion.Unicode18_0)]
    public void CaseMappingsAreVersionedAcrossInterpretedAutoAndExplicitCompilation(UnicodeVersion version)
    {
        RegexProfile[] profiles =
        [
            new EcmaScriptProfile(EcmaScriptFlags.IgnoreCase, version),
            new EcmaScriptProfile(EcmaScriptFlags.IgnoreCase | EcmaScriptFlags.Unicode, version),
            new XPathProfile(XPathFlags.IgnoreCase, version)
        ];
        foreach (var (profile, addition) in profiles.SelectMany(p => Additions, (p, a) => (p, a)))
        {
            var added = version >= addition.Since;
            var source = $"({addition.Capital}|a)+x";
            var subject = $"{addition.Small}x";
            var interpreted = RegexPattern.Parse(source, profile, new(executionMode: RegexExecutionMode.Interpreted));
            Assert.Equal(added, interpreted.IsMatch(subject));
            Assert.Equal(added, RegexPattern.Parse(source, profile, new(executionMode: RegexExecutionMode.Auto)).IsMatch(subject));
#if !GREGSEX_NETSTANDARD_ASSET
            var compiled = interpreted.WithInterpretedKernels();
            Assert.True(compiled.HasKernels);
            Assert.Same(profile, compiled.Profile);
            Assert.Equal(added, compiled.IsMatch(subject));
            Assert.True(compiled.IsMatch("ax"));
#endif
        }
    }

    [Fact]
    public void XmlHostFunctionsHonorExplicitVersionsWithoutChangingDefaults()
    {
        const UnicodeVersion version = UnicodeVersion.Unicode17_0;
        Assert.False(XsdFunctions.IsValid(SideticLetter, @"\p{L}"));
        Assert.True(XsdFunctions.IsValid(SideticLetter, @"\p{L}", unicodeVersion: version));
        Assert.False(XPathFunctions.Matches(SideticLetter, @"\p{L}"));
        Assert.True(XPathFunctions.Matches(SideticLetter, @"\p{L}", unicodeVersion: version));
        Assert.Equal(SideticLetter, XPathFunctions.Replace(SideticLetter, @"\p{L}", "x"));
        Assert.Equal("x", XPathFunctions.Replace(SideticLetter, @"\p{L}", "x", unicodeVersion: version));
        Assert.Equal(new[] { "1", "2" }, XPathFunctions.Tokenize("1" + SideticLetter + "2", @"\p{L}", unicodeVersion: version));
        var oldResult = XPathFunctions.AnalyzeString(SideticLetter, @"(\p{L})");
        Assert.Equal(XPathAnalyzeNodeKind.NonMatch, Assert.Single(oldResult.Nodes).Kind);
        var result = XPathFunctions.AnalyzeString(SideticLetter, @"(\p{L})", unicodeVersion: version);
        Assert.Equal(XPathAnalyzeNodeKind.Match, result.Nodes[0].Kind);
        Assert.Equal(new RegexMatchRange(0, 2), result.Nodes[0].Range);
        Assert.Contains(result.Nodes, node => node.Kind == XPathAnalyzeNodeKind.Group);
    }

    [Theory]
    // U+1DF95, new in 18, is the first character of two UTF-16 units that folds to one of one unit, U+00DF. A plan that
    // reads one unit for a literal of the BMP would miss it or report the wrong range.
    [InlineData("{0}")]
    [InlineData("{0}+")]
    [InlineData("{0}*b")]
    [InlineData("a{0}b")]
    [InlineData("a{0}{0}")]
    [InlineData("a.*{0}")]
    [InlineData("^.{{1,3}}{0}")]
    [InlineData("[{0}q]")]
    [InlineData("[^{0}a]")]
    [InlineData("[{0}]+b")]
    [InlineData("({0}|q)b")]
    [InlineData("({0}|a)+b")]
    [InlineData("({0}).*\\1")]
    [InlineData("{0}(?=b)", false)]
    [InlineData("(?<={0})b", false)]
    [InlineData("(?<!{0})b", false)]
    [InlineData("\\b{0}", false)]
    public void SpellingsOfDifferentLengthsMatchAlike(string shape, bool xpath = true)
    {
        const char sharpS = '\u00DF';
        string[] subjects = ["{0}", "a{0}b", "{0}{0}b", "q{0}a{0}{0}b", "b-a{0}", "a", new string('-', 90) + "a{0}{0}b"];
        List<Func<UnicodeVersion, RegexProfile>> profiles =
        [
            version => new EcmaScriptProfile(EcmaScriptFlags.IgnoreCase | EcmaScriptFlags.Unicode, version),
            version => new EcmaScriptProfile(EcmaScriptFlags.IgnoreCase | EcmaScriptFlags.UnicodeSets, version)
        ];
        if (xpath)
        {
            profiles.Add(version => new XPathProfile(XPathFlags.IgnoreCase, version));
        }

        List<string> wrong = [];
        foreach (var profile in profiles)
        {
            // The oracle is the answer Unicode 17 gives when both sides are written with U+00DF.
            var plain = RegexPattern.Parse(string.Format(shape, sharpS), profile(UnicodeVersion.Unicode17_0),
                new(executionMode: RegexExecutionMode.Interpreted));
            // XPath compares full lowercase or full uppercase, and U+1E9E and U+1DF95 share neither.
            string[] spellings = plain.Profile is XPathProfile ? ["\u00DF", "\U0001DF95"] : ["\u00DF", "\u1E9E", "\U0001DF95"];
            foreach (var spelling in spellings)
            {
                var source = string.Format(shape, spelling);
                var interpreted = RegexPattern.Parse(source, profile(UnicodeVersion.Unicode18_0), new(executionMode: RegexExecutionMode.Interpreted));
                List<(string Mode, RegexPattern Pattern)> patterns =
                [
                    ("interpreted", interpreted),
                    ("auto", RegexPattern.Parse(source, profile(UnicodeVersion.Unicode18_0), new(executionMode: RegexExecutionMode.Auto)))
                ];
#if !GREGSEX_NETSTANDARD_ASSET
                if (!shape.Contains("\\1")) // A kernel has no backreferences.
                {
                    patterns.Add(("kernels", interpreted.WithInterpretedKernels()));
                }
#endif
                foreach (var (subject, written) in subjects.SelectMany(s => spellings, (s, w) => (s, w)))
                {
                    var reference = string.Format(subject, sharpS);
                    var status = Find(plain, reference, out var expected);
                    int Map(int offset) => offset + (written.Length - 1) * reference.AsSpan(0, offset).ToArray().Count(c => c == sharpS);
                    var mapped = status == RegexSearchStatus.Match
                        ? new RegexMatchRange(Map(expected.Index), Map(expected.Index + expected.Length) - Map(expected.Index)) : default;
                    foreach (var (mode, pattern) in patterns)
                    {
                        var actualStatus = Find(pattern, string.Format(subject, written), out var actual);
                        if (actualStatus != status || actual != mapped)
                        {
                            wrong.Add($"{mode} {pattern.Profile} /{source}/ on \"{string.Format(subject, written)}\": {actualStatus} {actual}, expected {status} {mapped}");
                        }
                    }
                }
            }
        }

        Assert.Empty(wrong);

        static RegexSearchStatus Find(RegexPattern pattern, string subject, out RegexMatchRange range)
        {
            using var workspace = pattern.CreateWorkspace();
            return workspace.Find(subject, 0, out range);
        }
    }

    [Theory]
    [InlineData(UnicodeVersion.Unicode16_0)]
    [InlineData(UnicodeVersion.Unicode17_0)]
    [InlineData(UnicodeVersion.Unicode18_0)]
    public void SelectedDatasetsRemainBudgetedAndIndependent(UnicodeVersion version)
    {
        var tiny = new CompileBudget(new(maxPlanBytes: 1));
        Assert.False(EcmaUnicodeData.TryCreate(version, ref tiny, out _, out var diagnostic));
        Assert.Equal(RegexDiagnosticCode.PlanLimitExceeded, diagnostic.Code);
        var memory = new CompileBudget(new(maxCompileMemoryBytes: 1));
        Assert.False(EcmaUnicodeData.TryCreate(version, ref memory, out _, out diagnostic));
        Assert.Equal(RegexDiagnosticCode.CompileMemoryLimitExceeded, diagnostic.Code);
        var budget = new CompileBudget(new());
        Assert.True(EcmaUnicodeData.TryCreate(version, ref budget, out var data, out _));
        var next = new CompileBudget(new());
        Assert.True(EcmaUnicodeData.TryCreate(version, ref next, out var same, out _));
        Assert.Same(data, same);
        Assert.Equal(EcmaUnicodeData.ReferenceBytes, next.ReservedBytes);
        var xml = new CompileBudget(new());
        Assert.True(XmlUnicodeData.TryCreate(version, ref xml, out var xmlData, out _));
        Assert.Equal(XmlUnicodeData.GetRetainedBytes(version), xml.ReservedBytes);
        Assert.Equal(new XsdProfile(version).DataId, xmlData!.DataId);
    }

    [Fact]
    public void DifferentVersionsCanBeUsedConcurrently()
    {
        Parallel.For(0, 32, i =>
        {
            var version = (UnicodeVersion)(1600 + 100 * (i % 3));
            var ecma = RegexPattern.Parse(@"\p{L}+", new EcmaScriptProfile(EcmaScriptFlags.Unicode, version));
            var xpath = RegexPattern.Parse(@"\p{L}+", new XPathProfile(unicodeVersion: version));
            foreach (var addition in Additions)
            {
                Assert.Equal(version >= addition.Since, ecma.IsMatch(addition.Letter));
                Assert.Equal(version >= addition.Since, xpath.IsMatch(addition.Letter));
            }
        });
    }
}
