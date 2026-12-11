using GregsEx.Contracts;
using GregsEx.Contracts.Acceleration;
using GregsEx.Execution.Compiled;
using Xunit;

namespace GregsEx.Tests.Execution.Compiled;

// The kernel interpreter (prototype) runs the same CoreKernelPlan the FEC lowering compiles, under the same CoreKernel
// contract. The FEC kernel is the oracle here, at the kernel boundary: for every plan the differential suites lower,
// both kernels must return the same code, the same work count and the same capture slots, for every input and start,
// with and without capture tracking, and under a small step budget and a small backtrack stack.
public class KernelInterpreterParityTests
{
    private const int StackInts = CompiledRegularExecutor.StackInts;

    private static IEnumerable<(string Name, CoreKernelPlan Plan, IReadOnlyList<string> Inputs)> Plans(string suite)
    {
        switch (suite)
        {
            case "core":
                {
                    var inputs = CompiledDifferentialTests.Inputs(lone: true).ToList();
                    foreach (var pattern in CompiledDifferentialTests.Patterns)
                    {
                        foreach (var mode in new[] { RegularCoreMode.UnicodeScalars, RegularCoreMode.Utf16CodeUnits })
                        {
                            foreach (var flags in new[] { RegularCoreFlags.None, RegularCoreFlags.DotAll })
                            {
                                if (TryPlan(pattern, new RegularCoreProfile(mode, flags), out var plan))
                                {
                                    yield return ($"{pattern} {mode} {flags}", plan!, inputs);
                                }
                            }
                        }
                    }

                    break;
                }
            case "fuzz":
                {
                    for (var seed = 1; seed <= 4; seed++)
                    {
                        var random = new Random(seed * 7919);
                        for (var i = 0; i < 400; i++)
                        {
                            var pattern = CompiledFuzzTests.Alt(random, 0);
                            var inputs = Enumerable.Range(0, 12).Select(_ => CompiledFuzzTests.Subject(random)).ToList();
                            if (TryPlan(pattern, new RegularCoreProfile(RegularCoreMode.Utf16CodeUnits), out var plan))
                            {
                                yield return (pattern, plan!, inputs);
                            }
                        }
                    }

                    break;
                }
            case "ecma":
                {
                    var inputs = EcmaCompiledDifferentialTests.Inputs().ToList();
                    foreach (var pattern in EcmaCompiledDifferentialTests.Patterns)
                    {
                        foreach (var flags in new[]
                        {
                            EcmaScriptFlags.None, EcmaScriptFlags.IgnoreCase, EcmaScriptFlags.Multiline | EcmaScriptFlags.DotAll,
                            EcmaScriptFlags.Unicode, EcmaScriptFlags.Unicode | EcmaScriptFlags.IgnoreCase,
                            EcmaScriptFlags.Unicode | EcmaScriptFlags.Multiline | EcmaScriptFlags.DotAll, EcmaScriptFlags.Sticky,
                            EcmaScriptFlags.Sticky | EcmaScriptFlags.Unicode | EcmaScriptFlags.IgnoreCase,
                        })
                        {
                            if (TryPlan(pattern, new EcmaScriptProfile(flags), out var plan))
                            {
                                yield return ($"{pattern} {flags}", plan!, inputs);
                            }
                        }
                    }

                    break;
                }
            case "pcre2":
                {
                    var inputs = Pcre2CompiledDifferentialTests.Inputs().ToList();
                    foreach (var pattern in Pcre2CompiledDifferentialTests.Patterns)
                    {
                        foreach (var flags in Pcre2CompiledDifferentialTests.Modes)
                        {
                            if (TryPlan(pattern, new Pcre2Profile(Pcre2CodeUnitWidth.Sixteen, flags), out var plan))
                            {
                                yield return ($"{pattern} {flags}", plan!, inputs);
                            }
                        }
                    }

                    break;
                }
            case "xml":
                {
                    var inputs = XmlCompiledDifferentialTests.Inputs().ToList();
                    foreach (var pattern in XmlCompiledDifferentialTests.Patterns)
                    {
                        var profiles = new List<RegexProfile> { new XsdProfile() };
                        foreach (var flags in new[]
                        {
                            XPathFlags.None, XPathFlags.IgnoreCase, XPathFlags.Multiline, XPathFlags.DotAll,
                            XPathFlags.Multiline | XPathFlags.DotAll | XPathFlags.IgnoreCase, XPathFlags.IgnoreWhitespace, XPathFlags.Quote,
                        })
                        {
                            profiles.Add(new XPathProfile(flags));
                        }

                        foreach (var profile in profiles)
                        {
                            if (TryPlan(pattern, profile, out var plan))
                            {
                                yield return ($"{pattern} {profile}", plan!, inputs);
                            }
                        }
                    }

                    break;
                }
            case "oniguruma-calls":
                {
                    var inputs = OnigurumaCallKernelTests.Subjects();
                    foreach (var (rule, source) in OnigurumaCallKernelTests.GrammarPatterns())
                    {
                        var pattern = OnigurumaPattern.Parse(source, RegexProfiles.OnigurumaTextMate, OnigurumaCallKernelTests.Options);
                        if (OnigKernelPlan.TryPlan(pattern.Source, pattern.Profile, pattern.CompileOptions.Limits, LoweringLimits.Default, out var plan, out _, out _)
                            && plan is not null)
                        {
                            yield return (rule, plan, inputs);
                        }
                    }

                    break;
                }
        }
    }

    private static bool TryPlan(string pattern, RegexProfile profile, out CoreKernelPlan? plan)
    {
        plan = null;
        try
        {
            var parsed = RegexPattern.Parse(pattern, profile, new RegexCompileOptions(RegexInputKind.Utf16, RegexExecutionMode.Interpreted));
            return KernelPlanner.TryPlan(parsed, out plan, out _) && plan is not null;
        }
        catch (RegexParseException)
        {
            return false;
        }
    }

    public static IEnumerable<TheoryDataRow<string>> Suites()
        => new[] { "core", "fuzz", "ecma", "pcre2", "xml", "oniguruma-calls" }.Select(s => new TheoryDataRow<string>(s));

    [Theory]
    [MemberData(nameof(Suites))]
    public void InterpreterAgreesWithTheCompiledKernel(string suite)
    {
        var plans = 0;
        var calls = 0L;
        foreach (var (name, plan, inputs) in Plans(suite))
        {
            foreach (var track in new[] { false, true })
            {
                var compiled = CoreKernelLowering.Compile(plan, track);
                if (compiled is null)
                {
                    continue;
                }

                var interpreted = new CoreKernelInterpreter(plan, track).AsKernel();
                plans++;
                var slots = track ? 2 * plan.GroupCount : 2;
                var registers = track ? plan.OpenGroups.Length : 0;
                // Buffers are reused across calls: both kernels start every call from identical (garbage) storage as long
                // as they wrote identical values before, which the final comparison of each input checks.
                var large = new Buffers(slots, StackInts + registers);
                var small = new Buffers(slots, 3 * 2 + registers);
                for (var i = 0; i < inputs.Count; i++)
                {
                    var input = inputs[i];
                    for (var start = 0; start <= input.Length; start++)
                    {
                        // Unbounded, then (on a sample) a small budget with a polling guard, then a small stack.
                        calls += Compare(name, track, compiled, interpreted, input, start, large, 50_000_000, poll: false);
                        if ((i + start) % 3 == 0)
                        {
                            calls += Compare(name, track, compiled, interpreted, input, start, large, 1 + ((i * 7 + start) % 40), poll: true);
                            calls += Compare(name, track, compiled, interpreted, input, start, small, 50_000_000, poll: false);
                        }
                    }

                    Assert.True(large.StackA.AsSpan().SequenceEqual(large.StackB) && small.StackA.AsSpan().SequenceEqual(small.StackB),
                        $"{name} (track={track}) on \"{input}\": the kernels left different backtrack stacks");
                }
            }
        }

        Assert.True(plans > 0, $"No {suite} pattern was lowered.");
        Assert.True(calls > 0);
    }

    private sealed class Buffers
    {
        internal readonly int[] CapsA, CapsB, StackA, StackB;

        internal Buffers(int slots, int stackInts)
        {
            CapsA = new int[slots];
            CapsB = new int[slots];
            StackA = new int[stackInts];
            StackB = new int[stackInts];
            // Identical garbage in both, so neither kernel can depend on cleared storage the other does not see.
            for (var k = 0; k < stackInts; k++)
            {
                StackA[k] = StackB[k] = (int)(unchecked((uint)k * 2654435761u) >> 8);
            }
        }
    }

    private static int Compare(string name, bool track, CoreKernel compiled, CoreKernel interpreted, string input, int start,
        Buffers buffers, long maxSteps, bool poll)
    {
        var capsA = buffers.CapsA;
        var capsB = buffers.CapsB;
        Array.Fill(capsA, 7);
        Array.Fill(capsB, 7);
        long workA = 0, workB = 0;
        var guardA = poll ? new KernelGuard(new RunBudget(long.MaxValue, CancellationToken.None, TimeSpan.FromHours(1))) : KernelGuard.None;
        var guardB = poll ? new KernelGuard(new RunBudget(long.MaxValue, CancellationToken.None, TimeSpan.FromHours(1))) : KernelGuard.None;
        var a = compiled(input, start, capsA, buffers.StackA, maxSteps, ref workA, ref guardA);
        var b = interpreted(input, start, capsB, buffers.StackB, maxSteps, ref workB, ref guardB);
        if (a != b || workA != workB || !capsA.AsSpan().SequenceEqual(capsB))
        {
            Assert.Fail($"{name} (track={track}, steps={maxSteps}, stack={buffers.StackA.Length}) on \"{input}\" from {start}: "
                + $"compiled {a} work {workA} caps [{string.Join(",", capsA)}], interpreted {b} work {workB} caps [{string.Join(",", capsB)}]");
        }

        return 1;
    }

    // End to end: the interpreter's kernels behind the executors the generated kernels use, against the interpreted
    // pattern, for the ECMAScript and RegularCore suites.
    [Theory]
    [InlineData("ecma")]
    [InlineData("core")]
    public void InterpretedKernelPatternsAgreeWithTheInterpreter(string suite)
    {
        var patterns = suite == "ecma"
            ? EcmaCompiledDifferentialTests.Patterns.Select(p => (p, (RegexProfile)new EcmaScriptProfile(EcmaScriptFlags.None)))
            : CompiledDifferentialTests.Patterns.Select(p => (p, (RegexProfile)new RegularCoreProfile(RegularCoreMode.Utf16CodeUnits)));
        var inputs = suite == "ecma" ? EcmaCompiledDifferentialTests.Inputs().ToList() : CompiledDifferentialTests.Inputs(lone: true).ToList();
        var wrapped = 0;
        foreach (var (pattern, profile) in patterns)
        {
            RegexPattern oracle;
            try
            {
                oracle = RegexPattern.Parse(pattern, profile, new RegexCompileOptions(RegexInputKind.Utf16, RegexExecutionMode.Interpreted));
            }
            catch (RegexParseException)
            {
                continue;
            }

            if (!KernelInterpreterPatterns.TryApply(oracle, out var kernels))
            {
                continue;
            }

            wrapped++;
            var expected = oracle.CreateWorkspace();
            var actual = kernels!.CreateWorkspace();
            var groupsA = new RegexCapture[oracle.GroupCount];
            var groupsB = new RegexCapture[oracle.GroupCount];
            foreach (var input in inputs)
            {
                for (var start = 0; start <= input.Length; start++)
                {
                    Assert.Equal(expected.IsMatch(input, start), actual.IsMatch(input, start));
                    var sa = expected.Find(input, start, out var ra);
                    var sb = actual.Find(input, start, out var rb);
                    Assert.True(sa == sb && ra == rb, $"{pattern} Find on \"{input}\" from {start}: {sa} {ra} vs {sb} {rb}");
                    sa = expected.FindCaptures(input, start, groupsA, out ra);
                    sb = actual.FindCaptures(input, start, groupsB, out rb);
                    Assert.True(sa == sb && ra == rb && groupsA.AsSpan().SequenceEqual(groupsB), $"{pattern} captures on \"{input}\" from {start}");
                }
            }
        }

        Assert.True(wrapped > 10, $"Only {wrapped} {suite} patterns got interpreted kernels.");
    }
}
