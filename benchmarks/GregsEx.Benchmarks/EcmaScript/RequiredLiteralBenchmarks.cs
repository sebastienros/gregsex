using BenchmarkDotNet.Attributes;

namespace GregsEx.Benchmarks.EcmaScript;

[MemoryDiagnoser]
[ShortRunJob]
public class RequiredLiteralBenchmarks
{
    private EcmaScriptMatcher _matcher = null!;
    private readonly RegexCapture[] _groups = new RegexCapture[2];
    private string _subject = null!;

    [Params("short", "sparse", "dense", "miss", "false-hit")]
    public string Shape { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        if (!EcmaScriptMatcher.TryParse("([a-y]{3})needle(?=!)", new EcmaScriptProfile(EcmaScriptFlags.None),
            out var matcher, out var diagnostic))
        {
            throw new InvalidOperationException(diagnostic.ToString());
        }

        _matcher = matcher!;
        _subject = Shape switch
        {
            "short" => "abcneedle!",
            "sparse" => "abcneedle?" + new string('a', 8192) + "abcneedle!",
            "dense" => string.Concat(Enumerable.Repeat("abcneedle?", 820)) + "abcneedle!",
            "miss" => new string('a', 8192),
            "false-hit" => "abcneedle?" + new string('a', 8192),
            _ => throw new InvalidOperationException()
        };
        var expected = Shape is "miss" or "false-hit" ? -1 : _subject.Length - 10;
        if (Exec() != expected || (expected >= 0 &&
            (_groups[0] != new RegexCapture(true, expected, 9) || _groups[1] != new RegexCapture(true, expected, 3))))
        {
            throw new InvalidOperationException(Shape);
        }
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
    private readonly string _pattern = "([a-y]{3})" + new string('n', 256) + "(?=!)";
    private readonly EcmaScriptProfile _profile = new(EcmaScriptFlags.None);

    [Benchmark]
    public void Compile()
    {
        if (!EcmaScriptMatcher.TryParse(_pattern, _profile, out var matcher, out var diagnostic))
        {
            throw new InvalidOperationException(diagnostic.ToString());
        }

        matcher!.Dispose();
    }
}
