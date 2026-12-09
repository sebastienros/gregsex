using System.Buffers;
using System.Text.RegularExpressions;
using BenchmarkDotNet.Attributes;
using GregsEx.Contracts;
using GregsEx.Contracts.EcmaScript;
using GregsEx.Execution.Backtracking;
using GregsEx.Flavors.EcmaScript.Parsing;
using GregsEx.Flavors.EcmaScript.Unicode;

namespace GregsEx.Benchmarks.EcmaScript;

// One search of a 64 KiB subject that a host such as Jint runs on every RegExp.prototype.test/exec call: the subject is
// Jint's RegExpShapeBenchmark one (65,536 letters a..y from a fixed LCG, no z). The GregsEx rows search the way a host
// that sizes its own workspace does (EcmaExecutor.SearchPrevalidated with hostSized), the BCL rows with
// RegexOptions.Compiled, which is what Jint upgraded a reused pattern to before GregsEx, and the scan rows run the
// search primitive alone, so a row's distance from its scan is the cost around it.
//
// literal: none of abcdefghij's characters is rare in this subject, j included, which the rare-character pre-pass
// would pick. rare-literal: its rare character (z) is absent, so that pre-pass answers with one IndexOf. icase-literal:
// a case-insensitive literal. greedy-dotstar: the .* run reaches the end of the subject (it has no line terminator).
[MemoryDiagnoser]
[ShortRunJob]
public class EcmaScanBenchmarks
{
    private static readonly Dictionary<string, (string Pattern, EcmaScriptFlags Flags)> Shapes = new()
    {
        ["literal"] = ("abcdefghij", EcmaScriptFlags.None),
        ["rare-literal"] = ("abcdefghiz", EcmaScriptFlags.None),
        ["icase-literal"] = ("ZZQ", EcmaScriptFlags.IgnoreCase),
        ["greedy-dotstar"] = ("a.*a", EcmaScriptFlags.None),
    };

    private static readonly SearchValues<char> LineTerminators = SearchValues.Create("\n\r\u2028\u2029");

    private string _subject = null!;
    private EcmaExecutor _executor = null!;
    private int[] _states = null!, _registers = null!, _scratch = null!;
    private int _frames;
    private RegexCapture[] _groups = null!;
    private Regex _bcl = null!;
    private SearchValues<string>? _literal;

    [Params("literal", "rare-literal", "icase-literal", "greedy-dotstar")]
    public string Shape { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        var seed = 7;
        var chars = new char[65536];
        for (var i = 0; i < chars.Length; i++)
        {
            seed = (int)(((long)seed * 1103515245 + 12345) & 0x7fffffff);
            chars[i] = (char)(97 + seed % 25);
        }

        _subject = new string(chars);
        var (pattern, flags) = Shapes[Shape];
        var ignoreCase = (flags & EcmaScriptFlags.IgnoreCase) != 0;
        var profile = new EcmaScriptProfile(flags, UnicodeVersion.Unicode17_0);
        var budget = new CompileBudget(new RegexCompileLimits());
        if (!EcmaUnicodeData.TryCreate(UnicodeVersion.Unicode17_0, ref budget, out var unicode, out _) ||
            !new EcmaCompiler().TryCompile(pattern.AsSpan(), profile, unicode!, ref budget, out var program, out _) ||
            !new EcmaExecutorFactory().TryCreate(program!, unicode!, ref budget, out var executor, out _))
        {
            throw new InvalidOperationException($"{Shape} did not compile.");
        }

        _executor = (EcmaExecutor)executor!;
        _frames = 64;
        var capacity = _executor.GetRequiredCapacity(SearchOperation.Captures, _frames);
        _states = new int[capacity.StateSlots];
        _registers = new int[capacity.CaptureSlots];
        _scratch = new int[capacity.ScratchSlots];
        _groups = new RegexCapture[program!.GroupCount];
        _bcl = new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None));
        _literal = Shape == "greedy-dotstar" ? null
            : SearchValues.Create([pattern], ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        var expected = _bcl.Match(_subject);
        if (Test() != expected.Success || Exec() != (expected.Success ? expected.Length : -1) ||
            (_literal is null && ScanBcl() != ScanGregsEx()))
        {
            throw new InvalidOperationException($"{Shape}: GregsEx and the BCL disagree.");
        }
    }

    private RegexSearchStatus Search(SearchOperation operation, out RegexMatchRange match)
    {
        var state = new RunState(new WorkspaceBuffers(_states, _registers, _scratch), long.MaxValue, default, null, deferStart: true);
        return _executor.SearchPrevalidated(_subject.AsSpan(), 0, false, operation, _frames, ref state,
            operation == SearchOperation.Captures ? _groups : [], out match, hostSized: true);
    }

    [Benchmark]
    public bool Test() => Search(SearchOperation.Boolean, out _) == RegexSearchStatus.Match;

    [Benchmark]
    public int Exec() => Search(SearchOperation.Captures, out var match) == RegexSearchStatus.Match ? match.Length : -1;

    [Benchmark]
    public bool BclIsMatch() => _bcl.IsMatch(_subject);

    [Benchmark]
    public int BclMatch() => _bcl.Match(_subject) is { Success: true } m ? m.Length : -1;

    // The scan .NET Regex's compiled code runs: SearchValues<string> for a literal, and for /a.*a/ IndexOf('\n') from
    // the first a (.NET's . excludes only \n).
    [Benchmark]
    public int ScanBcl()
    {
        var span = _subject.AsSpan();
        if (_literal is { } literal)
        {
            return span.IndexOfAny(literal);
        }

        var a = span.IndexOf('a') + 1;
        var end = span.Slice(a).IndexOf('\n');
        return end < 0 ? span.Length : a + end;
    }

    // The scan GregsEx runs: the same SearchValues<string> for a literal, and for /a.*a/ the line-terminator search
    // from the first a (all four ECMAScript line terminators).
    [Benchmark]
    public int ScanGregsEx()
    {
        var span = _subject.AsSpan();
        if (_literal is { } literal)
        {
            return span.IndexOfAny(literal);
        }

        var a = span.IndexOf('a') + 1;
        var end = EcmaFastSet.IndexOfLineTerminator(span.Slice(a), LineTerminators);
        return end < 0 ? span.Length : a + end;
    }
}
