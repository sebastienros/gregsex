using GregsEx.Contracts.Acceleration;
using GregsEx.Execution.Compiled;
using GregsEx.Flavors.Pcre2.Integration;
using Xunit;

namespace GregsEx.Tests.Execution.Compiled;

// The PCRE2 plan builder resolves classes and caseless literals into BMP ranges from a few candidate code points, cached
// Unicode property sets and set algebra. The reference path evaluates the interpreter's predicates on every code unit
// instead; both must give the same plan (the fingerprint hashes every reachable class's ranges) for every pattern and mode.
public class Pcre2KernelPlanRangeTests
{
    private static readonly string[] ClassPatterns =
    [
        "[[:alpha:]]+", "[[:^alpha:]]x", @"\p{L}+", @"\P{Lu}\d", @"[\p{Greek}\d]+", @"[^\p{Han}\s]", @"\p{Xwd}+", @"\p{Xan}\p{Xps}",
        @"\p{Xsp}x", @"\p{Xuc}", @"[\p{Lu}&&\p{Latin}]", @"\pN+", @"\p{Zs}", @"\p{Cc}", @"\p{Cs}", @"\p{Any}", @"\p{L&}",
        "[a-zß]+x", "ǅ+", "k+", "[k-m]x", "ſ", "Kx", "[^\\W\\d_]+", @"\w+\d", @"\W\D\S", @"[\x{100}-\x{2000}]x", "[ÀÁÂ]+",
        @"[\x{1E9E}ß]", "[İıiI]+", "[iI]x", "İ", "ı", "[^a-z]+", "[^\\x{100}]x", @"[\s\S]", "[.]", @"[\d-z]+",
        "(?[ [a-z] - [aeiou] ])", "(?[ [a-z] & [d-q] ])", "(?[ [a-z] | [0-9] ])", "(?[ [a-z] ^ [d-q] ])", "(?[ ![a-z] ])",
        "[[a-z]--[aeiou]]+", "[[a-z]&&[d-q]]+", "[[a-z]~~[d-q]]+", @"[\p{L}--\p{Lu}]+",
    ];

    private static readonly (Pcre2CompileFlags Flags, Pcre2ExtraFlags Extra)[] Modes =
    [
        (Pcre2CompileFlags.None, Pcre2ExtraFlags.None),
        (Pcre2CompileFlags.Caseless, Pcre2ExtraFlags.None),
        (Pcre2CompileFlags.Utf, Pcre2ExtraFlags.None),
        (Pcre2CompileFlags.Utf | Pcre2CompileFlags.Caseless, Pcre2ExtraFlags.None),
        (Pcre2CompileFlags.Utf | Pcre2CompileFlags.Ucp, Pcre2ExtraFlags.None),
        (Pcre2CompileFlags.Utf | Pcre2CompileFlags.Ucp | Pcre2CompileFlags.Caseless, Pcre2ExtraFlags.None),
        (Pcre2CompileFlags.Ucp | Pcre2CompileFlags.Caseless, Pcre2ExtraFlags.None),
        (Pcre2CompileFlags.Utf | Pcre2CompileFlags.Caseless, Pcre2ExtraFlags.TurkishCasing),
        (Pcre2CompileFlags.Utf | Pcre2CompileFlags.Ucp | Pcre2CompileFlags.Caseless, Pcre2ExtraFlags.CaselessRestrict),
        (Pcre2CompileFlags.Utf | Pcre2CompileFlags.Ucp, Pcre2ExtraFlags.AsciiBsw),
        (Pcre2CompileFlags.AltExtendedClass, Pcre2ExtraFlags.None),
        (Pcre2CompileFlags.AltExtendedClass | Pcre2CompileFlags.Utf | Pcre2CompileFlags.Caseless, Pcre2ExtraFlags.None),
        (Pcre2CompileFlags.Dotall | Pcre2CompileFlags.Caseless, Pcre2ExtraFlags.None),
    ];

    public static IEnumerable<TheoryDataRow<string>> Suites() => [new("corpus"), new("classes")];

    [Theory]
    [MemberData(nameof(Suites))]
    public void RangeClassesGiveTheReferencePlan(string suite)
    {
        var cases = suite == "corpus"
            ? Pcre2CompiledDifferentialTests.Patterns.SelectMany(p => Pcre2CompiledDifferentialTests.Modes.Select(f => (p, f, Pcre2ExtraFlags.None)))
            : ClassPatterns.SelectMany(p => Modes.Select(m => (p, m.Flags, m.Extra)));
        var planned = 0;
        var classes = 0;
        foreach (var (pattern, flags, extra) in cases)
        {
            if (!RegexPattern.TryParse(pattern, new Pcre2Profile(Pcre2CodeUnitWidth.Sixteen, flags, extra), out var parsed, out _,
                    new RegexCompileOptions(executionMode: RegexExecutionMode.Interpreted)))
            {
                continue;
            }

            var program = ((Pcre2WorkspaceExecutor)parsed!.InterpreterExecutor).Executor.Program;
            var fast = Pcre2KernelPlan.TryCreate(program, LoweringLimits.Default, out var plan, out var reason);
            var reference = Pcre2KernelPlan.TryCreate(program, LoweringLimits.Default, out var referencePlan, out var referenceReason, referenceClasses: true);
            Assert.True(fast == reference && reason == referenceReason, $"{pattern} {flags} {extra}: {fast} '{reason}' vs reference {reference} '{referenceReason}'");
            if (!fast)
            {
                continue;
            }

            planned++;
            classes += plan!.Nodes.Count(n => n.Class is not null);
            Assert.True(plan.Fingerprint() == referencePlan!.Fingerprint(), $"{pattern} {flags} {extra}: the range-built plan differs from the reference");
        }

        Assert.True(planned > 50, $"Only {planned} {suite} patterns were planned.");
        Assert.True(classes > 50, $"Only {classes} classes were compared.");
    }
}
