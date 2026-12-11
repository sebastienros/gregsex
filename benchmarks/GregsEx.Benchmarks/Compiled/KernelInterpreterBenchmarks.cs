using BenchmarkDotNet.Attributes;
using GregsEx.Execution.Compiled;
using GregsEx.SourceGeneration;

namespace GregsEx.Benchmarks.Compiled;

public sealed record KernelTierScenario(string Flavor, string Name, string Pattern, string Flags, string Engine)
{
    public override string ToString() => $"{Flavor}/{Name}:{Engine}";
}

/// <summary>
/// Prototype comparison of the kernel interpreter (CoreKernelInterpreter running the lowered CoreKernelPlan without
/// generating code) against the tiers a caller has today: the reference interpreter, Auto without runtime compilation
/// (what NativeAOT and trimmed applications get), FEC runtime compilation (JIT only) and [GeneratedPattern] kernels.
/// Workload and text are CompiledShapeBenchmarks' (all matches over 64 KiB through RegexWorkspace.Find); the RegularCore
/// shapes are CompiledShapeBenchmarks', the ECMAScript ones CompiledEcmaBenchmarks'. Setup cross-checks every engine
/// against the reference interpreter. Run it on JIT and with --runtimes nativeaot10.0; under NativeAOT the FEC engine
/// cannot run and reports NA.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
[Config(typeof(ShapeConfig))]
public class KernelInterpreterBenchmarks
{
    public static readonly string[] Engines = ["interpreted", "auto-noncompiled", "kernel-interpreter", "fec-compiled", "source-generated"];

    [ParamsSource(nameof(Scenarios))]
    public KernelTierScenario Scenario { get; set; } = null!;

    // Only shapes the kernel planner lowers: the rest are served by a direct accelerated plan on every tier. Planning
    // generates no code, so this list is the same on JIT and NativeAOT.
    public static IEnumerable<KernelTierScenario> Scenarios()
    {
        foreach (var (name, pattern) in CompiledShapeBenchmarks.Shapes)
        {
            if (IsLowered(Parse("core", pattern, "", RegexExecutionMode.Interpreted)))
            {
                foreach (var engine in Engines)
                {
                    yield return new("core", name, pattern, "", engine);
                }
            }
        }

        foreach (var (name, pattern, flags) in CompiledEcmaBenchmarks.Shapes)
        {
            if (IsLowered(Parse("ecma", pattern, flags, RegexExecutionMode.Interpreted)))
            {
                foreach (var engine in Engines)
                {
                    yield return new("ecma", name, pattern, flags, engine);
                }
            }
        }
    }

    private static bool IsLowered(RegexPattern pattern) => KernelPlanner.TryPlan(pattern, out var plan, out _) && plan is not null;

    private static RegexPattern Parse(string flavor, string pattern, string flags, RegexExecutionMode mode)
    {
        var limits = new RegexMatchLimits(20_000_000_000L, 1L << 30);
        RegexProfile profile = flavor == "core"
            ? new RegularCoreProfile()
            : new EcmaScriptProfile(flags.Contains('i') ? EcmaScriptFlags.IgnoreCase : EcmaScriptFlags.None);
        return RegexPattern.Parse(pattern, profile, new RegexCompileOptions(RegexInputKind.Utf16, mode, defaultMatchLimits: limits));
    }

    private string _text = null!;
    private RegexWorkspace _workspace = null!;

    [GlobalSetup]
    public void Setup()
    {
        _text = CompiledShapeBenchmarks.BuildText();
        // What NativeAOT and trimmed applications get: Auto never compiles at run time.
        AppContext.SetSwitch(CompilationContract.AutoCompilationSwitch, false);
        var pattern = Create(Scenario);
        _workspace = pattern.CreateWorkspace(new(pattern.CaptureCapacity, allowGrowth: true));
        var oracle = Parse(Scenario.Flavor, Scenario.Pattern, Scenario.Flags, RegexExecutionMode.Interpreted);
        using var oracleSpace = oracle.CreateWorkspace(new(oracle.CaptureCapacity, allowGrowth: true));
        var expected = Scan(oracleSpace, _text);
        var actual = Scan(_workspace, _text);
        if (expected != actual)
        {
            throw new InvalidOperationException($"{Scenario}: checksum {actual} disagrees with the interpreter's {expected}.");
        }
    }

    private static RegexPattern Create(KernelTierScenario s)
    {
        switch (s.Engine)
        {
            case "interpreted":
                return Parse(s.Flavor, s.Pattern, s.Flags, RegexExecutionMode.Interpreted);
            case "auto-noncompiled":
                return Parse(s.Flavor, s.Pattern, s.Flags, RegexExecutionMode.Auto);
            case "kernel-interpreter":
                return KernelInterpreterPatterns.TryApply(Parse(s.Flavor, s.Pattern, s.Flags, RegexExecutionMode.Auto), out var kernels)
                    ? kernels!
                    : throw new InvalidOperationException($"{s}: the kernel planner declined the pattern.");
            case "fec-compiled":
                // Throws PlatformNotSupportedException under NativeAOT: the benchmark reports NA.
                return Parse(s.Flavor, s.Pattern, s.Flags, RegexExecutionMode.Auto).Compile();
            case "source-generated":
                return s.Flavor == "core" ? GeneratedShapes.Map[s.Pattern]() : GeneratedEcmaShapes.Map[(s.Pattern, s.Flags)]();
            default:
                throw new ArgumentException(s.Engine);
        }
    }

    [Benchmark]
    public long Run() => Scan(_workspace, _text);

    [GlobalCleanup]
    public void Cleanup() => _workspace.Dispose();

    private static long Scan(RegexWorkspace ws, string text)
    {
        long sum = 0;
        for (var at = 0; at <= text.Length;)
        {
            var status = ws.Find(text, at, out var r);
            if (status != RegexSearchStatus.Match)
            {
                if (status != RegexSearchStatus.NoMatch)
                {
                    throw new InvalidOperationException(status.ToString());
                }

                break;
            }

            sum += 1 + r.Index + r.Length;
            at = r.Length == 0 ? r.Index + 1 : r.Index + r.Length;
        }

        return sum;
    }
}

internal static partial class GeneratedEcmaShapes
{
    [GeneratedPattern(@"(the|and|of) ([a-z]+)", EcmaScriptFlags.None)] private static partial RegexPattern AltCaptures();
    [GeneratedPattern(@"[a-z]+(ing|ed)", EcmaScriptFlags.None)] private static partial RegexPattern LoopThenAlt();
    [GeneratedPattern(@"([a-z]+)=([a-z0-9]+)", EcmaScriptFlags.None)] private static partial RegexPattern KvCaptures();
    [GeneratedPattern(@"(ERROR|WARN) ([a-z]+)", EcmaScriptFlags.None)] private static partial RegexPattern LogLevel();
    [GeneratedPattern(@"(wi|ri)n[a-z]*", EcmaScriptFlags.None)] private static partial RegexPattern AltPrefixLoop();
    [GeneratedPattern(@"\b[a-z]+ing\b", EcmaScriptFlags.None)] private static partial RegexPattern WordIng();
    [GeneratedPattern(@"\d{4}-\d{2}-\d{2}", EcmaScriptFlags.None)] private static partial RegexPattern Date();
    [GeneratedPattern(@"error|warn", EcmaScriptFlags.IgnoreCase)] private static partial RegexPattern CiAlt();
    [GeneratedPattern(@"(the|and|of) ([a-z]+)", EcmaScriptFlags.IgnoreCase)] private static partial RegexPattern CiCaptures();

    internal static readonly Dictionary<(string Pattern, string Flags), Func<RegexPattern>> Map = new()
    {
        [(@"(the|and|of) ([a-z]+)", "")] = AltCaptures,
        [(@"[a-z]+(ing|ed)", "")] = LoopThenAlt,
        [(@"([a-z]+)=([a-z0-9]+)", "")] = KvCaptures,
        [(@"(ERROR|WARN) ([a-z]+)", "")] = LogLevel,
        [(@"(wi|ri)n[a-z]*", "")] = AltPrefixLoop,
        [(@"\b[a-z]+ing\b", "")] = WordIng,
        [(@"\d{4}-\d{2}-\d{2}", "")] = Date,
        [(@"error|warn", "i")] = CiAlt,
        [(@"(the|and|of) ([a-z]+)", "i")] = CiCaptures,
    };
}
