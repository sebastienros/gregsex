using GregsEx.Contracts;
using GregsEx.Contracts.Acceleration;
using GregsEx.Execution.Compiled;
using GregsEx.Flavors.EcmaScript.Integration;
using GregsEx.Flavors.EcmaScript.Unicode;
using Xunit;

namespace GregsEx.Tests.Execution.Compiled;

// The ECMAScript plan builder resolves sets, the word class and caseless literals from ranges and a fold index. The
// reference path evaluates every BMP code unit instead; both must give the same plan (the fingerprint hashes every
// reachable class's ranges) for every pattern and flag combination.
public class EcmaKernelPlanRangeTests
{
    private static readonly string[] ClassPatterns =
    [
        "[a-z]+x", "[^a-z]+x", "[A-Z0-9_]+", @"\w+@\w+", @"\W\d", @"[\s\S]x", @"[^\s]+", "[k-m]x", "k+", "K", "K+", "ſ",
        "[ſs]+", "ß+x", "[ßẞ]", "[İıiI]+", "[Ā- ]x", "[À-ÿ]+", "[^Ā]x", @"\p{L}+\d",
        @"\P{Lu}x", @"[\p{Greek}\d]+", @"\p{Script=Latin}+", "[\ud800-\udfff]x", "[😀-🙏]", @"[\u{1F600}-\u{1F64F}a]",
        @"\bk\b", @"\Bs\b", "(?i:k)s", "[\\w--\\d]+", "[\\p{L}&&\\p{Lu}]+", "[[a-z]--[aeiou]]+", "Σ+σ", "[ςσ]",
    ];

    private static readonly EcmaScriptFlags[] Flags =
    [
        EcmaScriptFlags.None, EcmaScriptFlags.IgnoreCase, EcmaScriptFlags.Unicode, EcmaScriptFlags.Unicode | EcmaScriptFlags.IgnoreCase,
        EcmaScriptFlags.UnicodeSets, EcmaScriptFlags.UnicodeSets | EcmaScriptFlags.IgnoreCase,
        EcmaScriptFlags.Multiline | EcmaScriptFlags.DotAll | EcmaScriptFlags.IgnoreCase, EcmaScriptFlags.Sticky | EcmaScriptFlags.Unicode,
    ];

    // 18 is the first version in which a character above the BMP folds to one below it.
    public static IEnumerable<TheoryDataRow<string, UnicodeVersion>> Suites() =>
    [
        new("corpus", UnicodeVersion.Unicode16_0), new("classes", UnicodeVersion.Unicode16_0),
        new("corpus", UnicodeVersion.Unicode18_0), new("classes", UnicodeVersion.Unicode18_0)
    ];

    [Theory]
    [MemberData(nameof(Suites))]
    public void RangeClassesGiveTheReferencePlan(string suite, UnicodeVersion version)
    {
        var patterns = suite == "corpus" ? EcmaCompiledDifferentialTests.Patterns : ClassPatterns;
        var planned = 0;
        var classes = 0;
        foreach (var pattern in patterns)
        {
            foreach (var flags in Flags)
            {
                if (!RegexPattern.TryParse(pattern, new EcmaScriptProfile(flags, version), out var parsed, out _,
                        new RegexCompileOptions(executionMode: RegexExecutionMode.Interpreted)))
                {
                    continue;
                }

                var program = ((EcmaWorkspaceExecutor)parsed!.InterpreterExecutor).Executor.Program;
                var budget = new CompileBudget(new RegexCompileLimits());
                Assert.True(EcmaUnicodeData.TryCreate(program.Profile.UnicodeVersion, ref budget, out var unicode, out _));
                var fast = EcmaKernelPlan.TryCreate(program, unicode!.CaseTables, LoweringLimits.Default, out var plan, out var reason);
                var reference = EcmaKernelPlan.TryCreate(program, unicode.CaseTables, LoweringLimits.Default, out var referencePlan, out var referenceReason,
                    referenceClasses: true);
                Assert.True(fast == reference && reason == referenceReason, $"{pattern} {flags}: {fast} '{reason}' vs reference {reference} '{referenceReason}'");
                if (!fast)
                {
                    continue;
                }

                planned++;
                classes += plan!.Nodes.Count(n => n.Class is not null);
                Assert.True(plan.Fingerprint() == referencePlan!.Fingerprint(), $"{pattern} {flags}: the range-built plan differs from the reference");
            }
        }

        Assert.True(planned > 50, $"Only {planned} {suite} patterns were planned.");
        Assert.True(classes > 50, $"Only {classes} classes were compared.");
    }
}
