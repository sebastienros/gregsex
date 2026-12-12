#nullable enable
using GregsEx.Flavors.Pcre2.Integration;

namespace GregsEx.Execution.Compiled;

// The kernel tier of the Pcre2 interpreter: the plan, run by interpreted kernels Auto attaches. No code is generated.
internal static class Pcre2CompiledBackend
{
    internal static bool TryCreate(Pcre2WorkspaceExecutor interpreter, out Pcre2CompiledExecutor? executor, out string reason, long maxAdditionalBytes = long.MaxValue)
    {
        executor = null;
        if (!TryPlan(interpreter, out var plan, out reason)
            || !InterpretedKernels.TryCreate(plan!, maxAdditionalBytes, out var plain, out var capture, out var bytes, out reason))
        {
            return false;
        }

        executor = new(interpreter, plain!, capture!) { KernelBytes = bytes };
        return true;
    }

    // Analysis only: usable by the build-time source generator.
    internal static bool TryPlan(Pcre2WorkspaceExecutor interpreter, out CoreKernelPlan? plan, out string reason)
        => SourcePlanner.PlanPcre2(interpreter.Executor.Program, out plan, out reason);
}
