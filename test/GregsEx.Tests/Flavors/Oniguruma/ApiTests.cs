using Xunit;

namespace GregsEx.Tests.Flavors.Oniguruma;

public class ApiTests
{
    private static OnigurumaPattern Pattern(string source, OnigurumaProfile? profile = null)
        => OnigurumaPattern.Parse(source, profile ?? RegexProfiles.OnigurumaTextMate);

    private static (RegexSearchStatus Status, RegexCapture[] Groups) Find(string source, string input, int startAt = 0, OnigurumaProfile? profile = null)
    {
        var pattern = Pattern(source, profile);
        var groups = new RegexCapture[pattern.GroupCount];
        var status = pattern.CreateWorkspace().FindCaptures(input, startAt, groups, out _);
        return (status, groups);
    }

    [Fact]
    public void ProfilesCarryTheirIdentity()
    {
        Assert.Equal("Oniguruma-6.9.10-OnigurumaSyntax-Utf16-v1", RegexProfiles.Oniguruma.Id);
        Assert.Equal("Oniguruma-6.9.10-Unicode16.0.0-4ef89209", RegexProfiles.Oniguruma.DataId);
        Assert.Equal(OnigurumaOptions.CaptureGroup, RegexProfiles.OnigurumaTextMate.Options);
        Assert.Throws<ArgumentException>(() => new OnigurumaProfile(OnigurumaOptions.CaptureGroup | OnigurumaOptions.DontCaptureGroup));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OnigurumaProfile((OnigurumaOptions)64));
    }

    [Theory]
    [InlineData("(a", RegexDiagnosticCode.InvalidSyntax, 0)]
    [InlineData("a)", RegexDiagnosticCode.InvalidSyntax, 1)]
    [InlineData("*a", RegexDiagnosticCode.InvalidSyntax, 0)]
    [InlineData("[z-a]", RegexDiagnosticCode.InvalidSyntax, 1)]
    [InlineData("\\k<missing>", RegexDiagnosticCode.InvalidSyntax, 0)]
    [InlineData("\\p{Nope}", RegexDiagnosticCode.InvalidSyntax, 0)]
    [InlineData("(?<n>a|\\g<n>b)", RegexDiagnosticCode.InvalidSyntax, 0)]
    [InlineData("(?{code})", RegexDiagnosticCode.UnsupportedFeature, 0)]
    [InlineData("(?~|a|b)", RegexDiagnosticCode.UnsupportedFeature, 0)]
    public void DiagnosticsLocateTheProblem(string source, RegexDiagnosticCode code, int offset)
    {
        Assert.False(OnigurumaPattern.TryParse(source, RegexProfiles.OnigurumaTextMate, out var pattern, out var diagnostic));
        Assert.Null(pattern);
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(offset, diagnostic.Offset);
        Assert.Equal(RegexOffsetUnit.Utf16CodeUnits, diagnostic.LocationUnit);
        Assert.Throws<RegexParseException>(() => OnigurumaPattern.Parse(source, RegexProfiles.OnigurumaTextMate));
    }

    // A nested negated class holding U+0000 is its true complement, as UTF-8 Oniguruma (vscode-oniguruma) computes it,
    // not every code point as UTF-16 not_code_range_buf's underflow makes it (issue #16).
    [Theory]
    [InlineData("[^\\x{00}-\\x{7F}]", " ", false)]
    [InlineData("[a[^\\x{00}-\\x{7F}]]", " ", false)]
    [InlineData("[a[^\\x{00}-\\x{7F}]]", "é", true)]
    [InlineData("[a[^\\x{00}-b]]", "b", false)]
    [InlineData("[a[^\\x{00}-b]]", "c", true)]
    [InlineData("[a[^\\x{00}]]", "\0", false)]
    [InlineData("[a[^\\x{00}]]", "x", true)]
    [InlineData("[[-\\w][^\\x{00}-\\x{7F}]]", " ", false)]
    [InlineData("[[-\\w][^\\x{00}-\\x{7F}]]", "-", true)]
    [InlineData("[a-z&&[^\\x{00}-c]]", "c", false)]
    [InlineData("[a-z&&[^\\x{00}-c]]", "d", true)]
    public void NestedNegatedClassHoldingNulIsItsComplement(string source, string input, bool expected)
        => Assert.Equal(expected ? RegexSearchStatus.Match : RegexSearchStatus.NoMatch, Pattern(source).CreateWorkspace().IsMatch(input));

    [Fact]
    public void LimitsAreDiagnosed()
    {
        var limits = new OnigurumaCompileOptions(new RegexCompileLimits(maxPatternUnits: 16, maxNestingDepth: 2, maxCaptureGroups: 2));
        Assert.False(OnigurumaPattern.TryParse("abcdefghijklmnopq", RegexProfiles.Oniguruma, out _, out var d, limits));
        Assert.Equal(RegexDiagnosticCode.PatternLimitExceeded, d.Code);
        Assert.False(OnigurumaPattern.TryParse("(?:(?:a))", RegexProfiles.Oniguruma, out _, out d, limits));
        Assert.Equal(RegexDiagnosticCode.NestingLimitExceeded, d.Code);
        Assert.False(OnigurumaPattern.TryParse("()()", RegexProfiles.Oniguruma, out _, out d, limits));
        Assert.Equal(RegexDiagnosticCode.CaptureLimitExceeded, d.Code);
    }

    [Fact]
    public void CapturesReportParticipation()
    {
        var (status, groups) = Find("(a)|(b)", "xb");
        Assert.Equal(RegexSearchStatus.Match, status);
        Assert.Equal(new RegexCapture(true, 1, 1), groups[0]);
        Assert.False(groups[1].Participated);
        Assert.Equal(new RegexCapture(true, 1, 1), groups[2]);
    }

    [Fact]
    public void NamedGroupsAndCaptureOptions()
    {
        // ONIG_OPTION_NONE: with a named group, unnamed groups do not capture.
        var plain = Pattern("(a)(?<n>b)(c)", RegexProfiles.Oniguruma);
        Assert.Equal(2, plain.GroupCount);
        Assert.Equal("n", plain.GetGroupName(1));
        Assert.Equal([1], plain.GetGroupNumbers("n").ToArray());
        Assert.False(OnigurumaPattern.TryParse("(a)(?<n>b)\\1", RegexProfiles.Oniguruma, out _, out _));

        // ONIG_OPTION_CAPTURE_GROUP (TextMate): every group captures, numbered left to right.
        var textMate = Pattern("(a)(?<n>b)(c)");
        Assert.Equal(4, textMate.GroupCount);
        Assert.Equal([2], textMate.GetGroupNumbers("n").ToArray());

        var none = Pattern("(a)(b)", new OnigurumaProfile(OnigurumaOptions.DontCaptureGroup));
        Assert.Equal(1, none.GroupCount);
    }

    [Fact]
    public void StartOffsetDoesNotHideLookBehindOrMoveBufferAnchors()
    {
        Assert.Equal(RegexSearchStatus.Match, Find("(?<=a)b", "ab", 1).Status);
        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\Ab", "ab", 1).Status);
        var (status, groups) = Find("\\Gb", "abb", 1);
        Assert.Equal(RegexSearchStatus.Match, status);
        Assert.Equal(1, groups[0].Index);
        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\Gb", "acb", 1).Status);
    }

    [Fact]
    public void LookBehindBodiesStopAtTheirPosition()
    {
        // As Oniguruma's right range: [\t ]*+ cannot take the space after "while".
        var (status, groups) = Find("(?<=(?:^while)[\\t ]*+)", "while x");
        Assert.Equal(RegexSearchStatus.Match, status);
        Assert.Equal(new RegexCapture(true, 5, 0), groups[0]);
    }

    [Fact]
    public void LineAnchorsFollowOniguruma()
    {
        Assert.Equal(new RegexCapture(true, 1, 0), Find("$", "a\nb").Groups[0]);
        Assert.Equal(new RegexCapture(true, 2, 0), Find("^b", "a\nb").Groups[0] with { Length = 0 });
        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\n^", "a\n").Status);
        Assert.Equal(new RegexCapture(true, 1, 0), Find("\\Z", "a\n").Groups[0]);
    }

    [Fact]
    public void UnicodeClassesUseOnigurumaData()
    {
        Assert.Equal(new RegexCapture(true, 0, 5), Find("\\w+", "héllo world").Groups[0]);
        Assert.Equal(new RegexCapture(true, 4, 3), Find("\\p{Greek}+", "abc αβγ").Groups[0]);
        Assert.Equal(new RegexCapture(true, 0, 3), Find("\\h+", "0aFg").Groups[0]);
        Assert.Equal(new RegexCapture(true, 0, 7), Find("(?i)straße", "STRASSE").Groups[0]);
        Assert.Equal(new RegexCapture(true, 0, 2), Find("\\X", "éx").Groups[0]);
    }

    [Fact]
    public void BacktrackingWorkIsBounded()
    {
        var pattern = OnigurumaPattern.Parse("(a+)+\\1b", RegexProfiles.Oniguruma,
            new OnigurumaCompileOptions(defaultMatchLimits: new RegexMatchLimits(maxWork: 10_000)));
        var workspace = pattern.CreateWorkspace();
        Assert.Equal(RegexSearchStatus.LimitExceeded, workspace.IsMatch(new string('a', 30) + "c"));
        Assert.True(workspace.LastWork > 10_000);
        Assert.Throws<RegexExecutionException>(() => pattern.IsMatch(new string('a', 30) + "c"));
    }

    [Fact]
    public void ShortDestinationsAndOffsetsAreRejected()
    {
        var pattern = Pattern("(a)(b)");
        var workspace = pattern.CreateWorkspace();
        Assert.Equal(RegexSearchStatus.DestinationTooSmall, workspace.FindCaptures("ab", 0, new RegexCapture[2], out var match));
        Assert.Equal(default, match);
        Assert.Throws<ArgumentOutOfRangeException>(() => workspace.Find("ab", 3, out _));
    }

    [Fact]
    public void WarmSearchesDoNotAllocate()
    {
        var pattern = Pattern("(?<![_$[:alnum:]])(?:(?<=\\.\\.\\.)|(?<!\\.))(export|declare)\\s+([_$[:alpha:]][_$[:alnum:]]*)(?=\\s*[(<])");
        var workspace = pattern.CreateWorkspace();
        var groups = new RegexCapture[pattern.GroupCount];
        const string input = "  export function foo(a, b) { return a + b; }  export declare bar<T>()";
        // Warm up over the same offsets, so the backtracking stacks reach the size these searches need.
        for (var i = 0; i < 100; i++)
        {
            workspace.FindCaptures(input, i % 20, groups, out _);
        }

        var matches = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            matches += workspace.FindCaptures(input, i % 20, groups, out _) == RegexSearchStatus.Match ? 1 : 0;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(100, matches);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void StackedQuantifiersCompileInLinearTime()
    {
        // Nested greedy quantifiers reduce as Oniguruma reduces them; others nest counters, not copies of the body.
        var stars = Pattern("a" + new string('*', 60_000), RegexProfiles.Oniguruma);
        Assert.Equal(RegexSearchStatus.Match, stars.CreateWorkspace().IsMatch("aaa"));
        var ranges = string.Concat(Enumerable.Repeat("{1,2}", 1_000));
        Assert.False(OnigurumaPattern.TryParse("a" + ranges, RegexProfiles.Oniguruma, out _, out var d));
        Assert.Equal(RegexDiagnosticCode.NestingLimitExceeded, d.Code);
        var deep = new OnigurumaCompileOptions(new RegexCompileLimits(maxNestingDepth: 4096));
        var nested = OnigurumaPattern.Parse("a" + string.Concat(Enumerable.Repeat("{1,2}", 200)), RegexProfiles.Oniguruma, deep);
        Assert.Equal(RegexSearchStatus.Match, nested.CreateWorkspace().IsMatch("a"));
        // Deeper than a thread pool stack holds: compiled on a stack sized for the tree, not a stack overflow.
        var unlimited = new OnigurumaCompileOptions(new RegexCompileLimits(maxPatternUnits: 1 << 20, maxNestingDepth: 1_000_000, maxCaptureGroups: 1_000_000));
        var deeper = OnigurumaPattern.Parse("a" + string.Concat(Enumerable.Repeat("{1,2}", 4_000)), RegexProfiles.Oniguruma, unlimited);
        Assert.Equal(RegexSearchStatus.Match, deeper.CreateWorkspace().IsMatch("a"));
        Assert.False(OnigurumaPattern.TryParse(string.Concat(Enumerable.Repeat("(?:", 100_000)) + new string(')', 100_000), RegexProfiles.Oniguruma, out _, out d, unlimited));
        Assert.Equal(RegexDiagnosticCode.NestingLimitExceeded, d.Code);
    }

    [Fact]
    public void TheTextMatePresetCarriesGrammarSizedLimits()
    {
        // The limits the TextMateSharp adapter passes (objective-c's platform list is 282k units); match limits stay default.
        var limits = OnigurumaCompileOptions.TextMate.Limits;
        Assert.Equal(1 << 22, limits.MaxPatternUnits);
        Assert.Equal(4096, limits.MaxNestingDepth);
        Assert.Equal(1 << 24, limits.MaxInstructions);
        Assert.Equal(1 << 20, limits.MaxClassRanges);
        Assert.Equal(32767, limits.MaxCaptureGroups);
        Assert.Equal(1L << 32, limits.MaxCompileWork);
        Assert.Equal(1L << 30, limits.MaxPlanBytes);
        Assert.Equal(1L << 30, limits.MaxCompileMemoryBytes);
        Assert.Equal(new RegexMatchLimits(), OnigurumaCompileOptions.TextMate.DefaultMatchLimits);
        Assert.Same(OnigurumaCompileOptions.TextMate, OnigurumaCompileOptions.TextMate);

        var platforms = "\\b(?:" + string.Join("|", Enumerable.Range(0, 30_000).Select(i => "platform" + i)) + ")\\b";
        Assert.True(platforms.Length > new RegexCompileLimits().MaxPatternUnits);
        Assert.False(OnigurumaPattern.TryParse(platforms, RegexProfiles.OnigurumaTextMate, out _, out var d));
        Assert.Equal(RegexDiagnosticCode.PatternLimitExceeded, d.Code);
        var pattern = OnigurumaPattern.Parse(platforms, RegexProfiles.OnigurumaTextMate, OnigurumaCompileOptions.TextMate);
        Assert.Equal(RegexSearchStatus.Match, pattern.CreateWorkspace().Find("on platform29999 only", 0, out var range));
        Assert.Equal(new RegexMatchRange(3, 13), range);
    }

    [Fact]
    public void MultiCodePointFoldsExpandLinearly()
    {
        var pattern = Pattern("(?i)" + new string('s', 50));
        Assert.Equal(RegexSearchStatus.Match, pattern.CreateWorkspace().IsMatch(string.Concat(Enumerable.Repeat("\u00DF", 25))));
        Assert.Equal(RegexSearchStatus.Match, pattern.CreateWorkspace().IsMatch(new string('S', 50)));
    }

    // The matcher's own work accounting is under test: Interpreted keeps Auto's kernels (which skip the redundant starts
    // and so finish this search within the limit) out of it.
    private static OnigurumaPattern Bounded(string source, long maxWork)
        => OnigurumaPattern.Parse(source, RegexProfiles.Oniguruma,
            new OnigurumaCompileOptions(defaultMatchLimits: new RegexMatchLimits(maxWork: maxWork), executionMode: RegexExecutionMode.Interpreted));

    [Fact]
    public void WorkIsBoundedPerSearchAcrossStarts()
    {
        // Every start runs to the space (the empty group keeps a start from skipping the run), so each costs little
        // but the starts together cost the square of the input.
        var input = new string('a', 5_000) + " c";
        var workspace = Bounded("()[ab]+c", 1_000_000).CreateWorkspace();
        Assert.Equal(RegexSearchStatus.LimitExceeded, workspace.IsMatch(input));
        Assert.Equal(RegexSearchStatus.NoMatch, Bounded("()[ab]+c", 100_000_000).CreateWorkspace().IsMatch(input));
    }

    [Fact]
    public void ForwardWorkIsCounted()
    {
        // No backtracking: each iteration's look-ahead rescans the rest of the input.
        var input = new string('a', 3_000) + " z";
        var workspace = Bounded("()(?:(?=[ab]*a)[ab])*z", 1_000_000).CreateWorkspace();
        Assert.Equal(RegexSearchStatus.LimitExceeded, workspace.IsMatch(input));
        Assert.True(workspace.LastWork > 1_000_000);
    }

    [Fact]
    public void CancellationIsPolledBeforeAnyResult()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var workspace = Pattern("a").CreateWorkspace();
        var options = new RegexMatchOptions { CancellationToken = source.Token };
        Assert.Equal(RegexSearchStatus.Cancelled, workspace.IsMatch("a", 0, options));
        Assert.Equal(RegexSearchStatus.Cancelled, workspace.Find("", 0, out _, options));
        Assert.Equal(RegexSearchStatus.Match, workspace.IsMatch("a"));
    }

    [Fact]
    public void TimeoutsStopLongSearches()
    {
        var workspace = Bounded("()[ab]+c", long.MaxValue / 2).CreateWorkspace();
        var input = new string('a', 200_000) + " c";
        var options = new RegexMatchOptions { Timeout = TimeSpan.FromMilliseconds(20) };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(RegexSearchStatus.TimedOut, workspace.IsMatch(input, 0, options));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        Assert.Equal(RegexSearchStatus.Match, workspace.IsMatch("ac", 0, options));
    }

    [Fact]
    public void MatchLimitOverridesCannotRaiseTheCeiling()
    {
        var workspace = Bounded("(a+)+\\1b", 10_000).CreateWorkspace();
        var lower = new RegexMatchOptions { Limits = new RegexMatchLimits(maxWork: 100) };
        Assert.Equal(RegexSearchStatus.LimitExceeded, workspace.IsMatch(new string('a', 20) + "c", 0, lower));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            workspace.IsMatch("a", 0, new RegexMatchOptions { Limits = new RegexMatchLimits(maxWork: 20_000) }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            workspace.IsMatch("a", 0, new RegexMatchOptions { Timeout = TimeSpan.Zero }));
        // The pattern's own ceiling comes back after an override.
        Assert.Equal(RegexSearchStatus.LimitExceeded, workspace.IsMatch(new string('a', 30) + "c"));
        Assert.True(workspace.LastWork > 10_000);
    }

    [Fact]
    public void ScannerCallsHonorCancellationAndTimeouts()
    {
        var scanner = new OnigurumaScanner(["()[ab]+c", "x"], RegexProfiles.OnigurumaTextMate,
            new OnigurumaCompileOptions(defaultMatchLimits: new RegexMatchLimits(maxWork: long.MaxValue / 2)));
        var line = new string('a', 200_000) + " cx";
        Assert.Equal(RegexSearchStatus.TimedOut,
            scanner.FindNextMatch(line, 0, out var index, new RegexMatchOptions { Timeout = TimeSpan.FromMilliseconds(20) }));
        Assert.Equal(-1, index);
        Assert.Equal(0, scanner.Captures.Length);
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Equal(RegexSearchStatus.Cancelled,
            scanner.FindNextMatch("ac", 0, out _, new RegexMatchOptions { CancellationToken = source.Token }));
        // Nothing stopped was cached.
        Assert.True(scanner.FindNextMatch("ac", 0, out index));
        Assert.Equal(0, index);
        Assert.True(scanner.FindNextMatch(line[^4..], 0, out index));
        Assert.Equal(1, index);
    }

    [Theory]
    [InlineData("abc", RegexDiagnosticCode.CompileWorkLimitExceeded)]
    [InlineData("\\p{L}", RegexDiagnosticCode.ClassLimitExceeded)]
    [InlineData("abcdefgh", RegexDiagnosticCode.CompileMemoryLimitExceeded)]
    [InlineData("(a|b|c|d)+", RegexDiagnosticCode.PlanLimitExceeded)]
    public void CompileResourcesAreBounded(string source, RegexDiagnosticCode code)
    {
        var limits = code switch
        {
            RegexDiagnosticCode.CompileWorkLimitExceeded => new RegexCompileLimits(maxCompileWork: 2),
            RegexDiagnosticCode.ClassLimitExceeded => new RegexCompileLimits(maxClassRanges: 16),
            RegexDiagnosticCode.CompileMemoryLimitExceeded => new RegexCompileLimits(maxCompileMemoryBytes: 64),
            _ => new RegexCompileLimits(maxPlanBytes: 64),
        };
        Assert.False(OnigurumaPattern.TryParse(source, RegexProfiles.Oniguruma, out _, out var d, new OnigurumaCompileOptions(limits)));
        Assert.Equal(code, d.Code);
        Assert.True(OnigurumaPattern.TryParse(source, RegexProfiles.Oniguruma, out _, out _));
    }

    // Outside a bracket class Oniguruma reads the word ctype of code points below U+0100 from its Latin-1 table, which
    // also has these General_Category No characters; bracket classes use the Unicode Word property, which does not.
    [Theory]
    [InlineData('\u00B2')]
    [InlineData('\u00B3')]
    [InlineData('\u00B9')]
    [InlineData('\u00BC')]
    [InlineData('\u00BD')]
    [InlineData('\u00BE')]
    public void Latin1NumbersAreWordCharactersOutsideBracketClasses(char c)
    {
        string text = c.ToString();
        Assert.Equal(RegexSearchStatus.Match, Find("\\A\\w", text).Status);
        Assert.Equal(RegexSearchStatus.Match, Find("\\A\\p{Word}", text).Status);
        Assert.Equal(RegexSearchStatus.Match, Find("(?i)\\A\\w", text).Status);
        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\A\\W", text).Status);
        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\A\\P{Word}", text).Status);
        Assert.Equal(RegexSearchStatus.NoMatch, Find("(?W)\\A\\w", text).Status);

        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\A[\\w]", text).Status);
        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\A[[:word:]]", text).Status);
        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\A[\\p{Word}]", text).Status);
        Assert.Equal(RegexSearchStatus.Match, Find("\\A[\\W]", text).Status);

        // No boundary between a letter and the character, one after it.
        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\Ax\\b", "x" + text).Status);
        Assert.Equal(RegexSearchStatus.Match, Find("\\Ax\\B", "x" + text).Status);
        Assert.Equal(RegexSearchStatus.Match, Find("\\Ax" + c + "\\b", "x" + text).Status);
        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\Ax" + c + "\\b", "x" + text + "y").Status);
        Assert.Equal(RegexSearchStatus.Match, Find("(?W)\\Ax\\b", "x" + text).Status);
    }

    // Under ignore-case a bracket class also gets the code points that fold to the same several code points as a member.
    [Theory]
    [InlineData("\u00DF", "\u1E9E")] // ß, ẞ: ss
    [InlineData("\u1F80", "\u1F88")] // ᾀ, ᾈ: ἀι
    [InlineData("\u1FB3", "\u1FBC")] // ᾳ, ᾼ: αι
    public void IgnoreCaseClassesCloseOverMultiCodePointFolds(string lower, string upper)
    {
        Assert.Equal(RegexSearchStatus.Match, Find("(?i)\\A[" + lower + "]\\z", upper).Status);
        Assert.Equal(RegexSearchStatus.Match, Find("(?i)\\A[" + upper + "]\\z", lower).Status);
        Assert.Equal(RegexSearchStatus.NoMatch, Find("(?i)\\A[^" + lower + "]", upper).Status);
        Assert.Equal(RegexSearchStatus.Match, Find("(?i)\\A[[:lower:]]\\z", upper).Status);
        Assert.Equal(RegexSearchStatus.Match, Find("(?i)\\A[\\p{Lu}\\p{Lt}]\\z", lower).Status);
        Assert.Equal(RegexSearchStatus.NoMatch, Find("\\A[" + lower + "]", upper).Status);
    }

    // A look-around over an ignore-case class also holds where one of its members' folds to several code points is
    // spelled: every spelling (?i)[\w-] holds (ss, ff, fi...) starts and ends with a word character, but the ss of
    // (?i)[ß] has no s in the class (native Oniguruma's results for ssx are in the edge-case corpus).
    [Theory]
    [InlineData("(?i)(?<![\\w-])b", "ßb", -1)]
    [InlineData("(?i)(?<![\\w-])b", "ﬁb", -1)]
    [InlineData("(?i)(?<![\\w-])b", "-b", -1)]
    [InlineData("(?i)(?<![\\w-])b", ".b", 1)]
    [InlineData("(?i)a(?![\\w-])", "aﬁ", -1)]
    [InlineData("(?i)a(?![\\w-])", "a.", 0)]
    [InlineData("(?i)(?<![ß])x", "ssx", -1)]
    [InlineData("(?i)(?<![ß])x", "sx", 1)]
    [InlineData("(?i)(?<=[ß])x", "ssx", 2)]
    [InlineData("(?i)x(?![ß])", "xs", 0)]
    public void LookAroundsHoldWhereAClassMemberFoldsToSeveralCodePoints(string source, string input, int start)
    {
        var (status, groups) = Find(source, input);
        Assert.Equal(start >= 0 ? RegexSearchStatus.Match : RegexSearchStatus.NoMatch, status);
        if (start >= 0)
        {
            Assert.Equal(start, groups[0].Index);
        }
    }

    // A loop whose body cannot start at the next unit leaves it, or fails short of its minimum, without trying an
    // iteration.
    [Theory]
    [InlineData("x(?:(a)b|c(d))*y", "xabcdy", 0, 6)]
    [InlineData("x(?:(a)b|c(d))*?y", "xabcdy", 0, 6)]
    [InlineData("x(?:(a)b|c(d)){2,}y", "xaby", -1, 0)]
    [InlineData("x(?:(a)b|c(d)){2,}y", "xabcdy", 0, 6)]
    [InlineData("(?:(a)|(b))*c", "zzc", 2, 1)]
    [InlineData("x(?:(a)|b)*$", "xab", 0, 3)]
    [InlineData("x(?:(a?)b?)*y", "xy", 0, 2)]
    [InlineData("(?:(\\w+)\\s*\\.\\s*)*(\\w+)\\(", "a . b.c(", 0, 8)]
    public void LoopsLeaveBodiesThatCannotStart(string source, string input, int start, int length)
    {
        var (status, groups) = Find(source, input);
        Assert.Equal(start >= 0 ? RegexSearchStatus.Match : RegexSearchStatus.NoMatch, status);
        if (start >= 0)
        {
            Assert.Equal(new RegexCapture(true, start, length), groups[0]);
        }
    }

    // Start filters and skips see through subexpression calls: a call starts as the group it calls, and a recursive call
    // may start with anything.
    [Theory]
    [InlineData("\\g<n>z(?<n>ab|c){0}", "xxabz", 2, 3)]
    [InlineData("\\g<n>z(?<n>ab|c){0}", "..cz", 2, 2)]
    [InlineData("\\g<n>x(?<n>a*){0}", "zzx", 2, 1)]
    [InlineData("(?<p>\\((?:[^()]|\\g<p>)*\\))", "a(b(c)d)e", 1, 7)]
    [InlineData("(?<x>a|b\\g<x>)c", "zbbac", 1, 4)]
    [InlineData("a|b\\g<0>c", "bbacc", 0, 5)]
    [InlineData("(?:\\s*\\.\\s*\\g<id>)*;(?<id>[a-z]+){0}", "x . y;", 1, 5)]
    public void StartBitsFollowSubexpressionCalls(string source, string input, int start, int length)
    {
        var (status, groups) = Find(source, input);
        Assert.Equal(RegexSearchStatus.Match, status);
        Assert.Equal(new RegexCapture(true, start, length), groups[0]);
    }
}
