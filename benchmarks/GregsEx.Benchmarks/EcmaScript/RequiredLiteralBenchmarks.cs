using BenchmarkDotNet.Attributes;

namespace GregsEx.Benchmarks.EcmaScript;

[MemoryDiagnoser]
[ShortRunJob]
public class RequiredLiteralBenchmarks
{
    private EcmaScriptMatcher _matcher = null!;
    private readonly RegexCapture[] _groups = new RegexCapture[2];
    private string _subject = null!;

    [Params("short", "sparse", "dense", "miss", "false-hit", "sticky-miss", "prefix", "bad-class",
        "bad-middle", "bounded", "bounded-bad", "bounded-short",
        "delimiter", "delimiter-short", "delimiter-dense", "delimiter-miss", "delimiter-sticky")]
    public string Shape { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        var flags = Shape is "sticky-miss" or "delimiter-sticky" ? EcmaScriptFlags.Sticky : EcmaScriptFlags.None;
        var delimiter = Shape.StartsWith("delimiter", StringComparison.Ordinal);
        var pattern = delimiter ? "([a-z]{1,3}):(?=[0-9])" : Shape switch
        {
            "prefix" => "(a)bcneedle(?=!)",
            "bounded" or "bounded-bad" or "bounded-short" => "([a-y]{1,3})needle(?=!)",
            _ => "([a-y]{3})needle(?=!)"
        };
        if (!EcmaScriptMatcher.TryParse(pattern, new EcmaScriptProfile(flags),
            out var matcher, out var diagnostic))
        {
            throw new InvalidOperationException(diagnostic.ToString());
        }

        _matcher = matcher!;
        var reserved = _matcher.ReservedBytes;
        _subject = Shape switch
        {
            "delimiter" => new string('a', 2048) + "abc:1",
            "delimiter-short" => "abc:1",
            "delimiter-dense" => new string(':', 2048) + "abc:1",
            "delimiter-miss" => new string('a', 2048),
            "delimiter-sticky" => new string('a', 65536),
            "short" or "bounded-short" => "abcneedle!",
            "bounded" => new string('a', 2048) + "abcneedle!",
            "bounded-bad" => string.Concat(Enumerable.Repeat("zzzneedle!", 200)) + "abcneedle!",
            "bad-middle" => string.Concat(Enumerable.Repeat("azcneedle!", 820)) + "abcneedle!",
            "sparse" => "abcneedle?" + new string('a', 8192) + "abcneedle!",
            "dense" or "prefix" => string.Concat(Enumerable.Repeat("abcneedle?", 820)) + "abcneedle!",
            "bad-class" => string.Concat(Enumerable.Repeat("zzzneedle!", 820)) + "abcneedle!",
            "sticky-miss" => new string('a', 65536),
            "miss" => new string('a', 8192),
            "false-hit" => "abcneedle?" + new string('a', 8192),
            _ => throw new InvalidOperationException()
        };
        var expected = Shape is "miss" or "false-hit" or "sticky-miss" or "delimiter-miss" or "delimiter-sticky"
            ? -1 : _subject.Length - (delimiter ? 5 : 10);
        if (Exec() != expected || _matcher.ReservedBytes != reserved || (expected >= 0 &&
            (_groups[0] != new RegexCapture(true, expected, delimiter ? 4 : 9) || _groups[1] != new RegexCapture(true, expected, Shape == "prefix" ? 1 : 3))))
        {
            throw new InvalidOperationException(Shape);
        }

        Console.WriteLine($"ECMA-PREP {Shape} reserved={reserved}");
    }

    [Benchmark]
    public int Exec() => _matcher.Exec(_subject, _groups, out var match) switch
    {
        RegexSearchStatus.Match => match.Index,
        RegexSearchStatus.NoMatch => -1,
        var status => throw new InvalidOperationException(status.ToString())
    };

    [GlobalCleanup]
    public void Cleanup() => _matcher.Dispose();
}

// Compilation is deliberately separate from warmed Exec. The assertion keeps the
// long literal on the general prefilter path instead of a whole-pattern plan.
[MemoryDiagnoser]
[ShortRunJob]
public class RequiredLiteralBenchmarksCompile
{
    private const string BoundedPattern = "([a-y]{1,3})needle(?=!)";
    private const string DelimiterPattern = "([a-z]{1,3}):(?=[0-9])";
    private readonly string _pattern = "([a-y]{3})" + new string('n', 256) + "(?=!)";
    private readonly EcmaScriptProfile _profile = new(EcmaScriptFlags.None);

    [GlobalSetup]
    public void Setup()
    {
        using var bounded = Parse(BoundedPattern);
        using var delimiter = Parse(DelimiterPattern);
        Console.WriteLine($"ECMA-COMPILE delimiter={delimiter.ReservedBytes}");
        using var longLiteral = Parse(_pattern);
        Console.WriteLine($"ECMA-COMPILE reserved: bounded={bounded.ReservedBytes} long={longLiteral.ReservedBytes}");
    }

    [Benchmark]
    public void Compile() => Parse(_pattern).Dispose();

    [Benchmark]
    public void CompileBounded() => Parse(BoundedPattern).Dispose();

    [Benchmark]
    public void CompileDelimiter() => Parse(DelimiterPattern).Dispose();

    private EcmaScriptMatcher Parse(string pattern)
    {
        if (!EcmaScriptMatcher.TryParse(pattern, _profile, out var matcher, out var diagnostic))
        {
            throw new InvalidOperationException(diagnostic.ToString());
        }

        return matcher!;
    }
}
