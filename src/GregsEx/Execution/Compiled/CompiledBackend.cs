#nullable enable
using GregsEx.Contracts.Acceleration;
using GregsEx.Execution.Thompson;

namespace GregsEx.Execution.Compiled;

// The kernel tier of the RegularCore interpreter: the plan, run by interpreted kernels Auto attaches. No code is generated.
internal static class CompiledBackend
{
    internal static bool TryCreate(ThompsonExecutor interpreter, out CompiledRegularExecutor? executor, out string reason, long maxAdditionalBytes = long.MaxValue)
    {
        executor = null;
        if (!TryPlan(interpreter, out var plan, out reason)
            || !InterpretedKernels.TryCreate(plan!, maxAdditionalBytes, out var plain, out var capture, out var bytes, out reason))
        {
            return false;
        }

        executor = new(new ThompsonExecutor(interpreter.Program, AcceleratorSwitches.Semantic), plain!, capture!) { KernelBytes = bytes };
        return true;
    }

    // Analysis only: usable by the build-time source generator.
    internal static bool TryPlan(ThompsonExecutor interpreter, out CoreKernelPlan? plan, out string reason)
        => SourcePlanner.PlanCore(interpreter.Program, interpreter.HasFastPath, out plan, out reason);
}
