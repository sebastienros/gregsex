#nullable enable
using System.Runtime.CompilerServices;
using GregsEx.Contracts.Acceleration;
using GregsEx.Flavors.Oniguruma;

namespace GregsEx.Execution.Compiled;

// The Oniguruma kernels' admission and result publication, shared by OnigurumaWorkspace and OnigurumaScanner. The kernel is
// a pure match function over UTF-16 units; everything it does not model re-enters the interpreter unchanged: subjects with
// surrogates (the interpreter owns character decoding), searches with options (their budget, cancellation and deadline
// live in the matcher), exhausted step budgets and abandoned backtracking.
internal static class OnigCompiledSearch
{
    private const long StepsPerUnit = 32;
    private const long StepsBase = 16384;

    // Interpreted kernels for the pattern's plan, within its plan-memory limit; false (with the planner's reason) when the
    // pattern is not lowered. No code is generated.
    internal static bool TryCreateKernels(OnigurumaPattern pattern, out CoreKernel? plain, out CoreKernel? capture,
        out CoreMatchAtKernel? matchAt, out string reason)
    {
        plain = capture = null;
        matchAt = null;
        if (!OnigKernelPlan.TryPlan(pattern.Source, pattern.Profile, pattern.CompileOptions.Limits, LoweringLimits.Default,
                out var plan, out reason, out _) || plan is null)
        {
            return false;
        }

        var limit = Math.Min(pattern.CompileOptions.Limits.MaxPlanBytes, pattern.CompileOptions.Limits.MaxCompileMemoryBytes);
        return InterpretedKernels.TryCreate(plan, limit, out plain, out capture, out matchAt, out _, out reason);
    }

    // Attempts one match at pos with searchStart via kernel; false sends the attempt to the interpreter.
    [MethodImpl(OnigMatcher.FullOpts)]
    internal static bool TryMatchAt(OnigurumaPattern pattern, CoreMatchAtKernel kernel, ReadOnlySpan<char> input, int pos, int searchStart,
        Span<int> captures, long maxSteps, ref int[]? stack, out RegexSearchStatus status, out long work, out int leadingEnd)
    {
        status = RegexSearchStatus.NoMatch;
        work = 0;
        leadingEnd = -1;
        if (maxSteps <= 0)
        {
            return false;
        }

        stack ??= new int[CompiledRegularExecutor.StackInts];
        var groups = pattern.GroupCount;
        var caps = captures[..(2 * groups)];
        var guard = KernelGuard.None;
        var code = kernel(input, pos, searchStart, caps, stack, maxSteps, ref work, ref guard, out leadingEnd);
        switch (code)
        {
            case CoreKernelResult.Match:
                if (groups > 1)
                {
                    for (var g = 1; g < groups; g++)
                    {
                        if (caps[2 * g] < 0 || caps[2 * g + 1] < caps[2 * g])
                        {
                            caps[2 * g] = caps[2 * g + 1] = -1;
                        }
                    }
                }

                status = RegexSearchStatus.Match;
                return true;
            case CoreKernelResult.NoMatch:
                return true;
            default:
                return false;
        }
    }

    // Runs the kernel when it applies; false sends the search to the interpreter. captures holds 2 ints per group; only
    // group zero is published unless trackCaptures.
    internal static bool TryRun(OnigurumaPattern pattern, ReadOnlySpan<char> input, int startAt, Span<int> captures, bool trackCaptures,
        ref int[]? stack, out RegexSearchStatus status, out long work)
    {
        status = RegexSearchStatus.NoMatch;
        work = 0;
        // The kernel itself reports a subject with a surrogate (SurrogateEncountered), after its search-level prefilters.
        var kernel = trackCaptures ? pattern.CaptureKernel : pattern.PlainKernel;
        if (kernel is null)
        {
            return false;
        }

        // The kernel hands a search that backtracks heavily to the interpreter early only when the interpreter has a
        // better algorithm for it: a failure memo over every resume point. Where the memo does not apply or leaves some
        // out (inside calls, look-arounds and atomic groups), the interpreter would only repeat the kernel's work, so the
        // kernel runs to the work limit.
        var allowed = !pattern.Program.MemoComplete ? pattern.MatchLimits.MaxWork
            : Math.Min(pattern.MatchLimits.MaxWork, StepsPerUnit * (input.Length - startAt) + StepsBase);
        if (allowed <= 0)
        {
            return false;
        }

        stack ??= new int[CompiledRegularExecutor.StackInts];
        var groups = pattern.GroupCount;
        var caps = captures[..(trackCaptures ? 2 * groups : 2)];
        var guard = KernelGuard.None;
        var code = kernel(input, startAt, caps, stack, allowed, ref work, ref guard);
        switch (code)
        {
            case CoreKernelResult.Match:
                if (trackCaptures)
                {
                    for (var g = 1; g < groups; g++)
                    {
                        if (caps[2 * g] < 0 || caps[2 * g + 1] < caps[2 * g])
                        {
                            caps[2 * g] = caps[2 * g + 1] = -1;
                        }
                    }
                }

                status = RegexSearchStatus.Match;
                return true;
            case CoreKernelResult.NoMatch:
                return true;
            default:
                return false;
        }
    }
}
