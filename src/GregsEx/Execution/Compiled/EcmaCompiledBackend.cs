#nullable enable
using GregsEx.Flavors.EcmaScript.Integration;

namespace GregsEx.Execution.Compiled;

// The kernel tier of the Ecma interpreter: the plan, run by interpreted kernels Auto attaches. No code is generated.
internal static class EcmaCompiledBackend
{
    internal static bool TryCreate(EcmaWorkspaceExecutor interpreter, out EcmaCompiledExecutor? executor, out string reason, long maxAdditionalBytes = long.MaxValue)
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
    internal static bool TryPlan(EcmaWorkspaceExecutor interpreter, out CoreKernelPlan? plan, out string reason)
        => SourcePlanner.PlanEcma(interpreter.Executor.Program, out plan, out reason);
}
