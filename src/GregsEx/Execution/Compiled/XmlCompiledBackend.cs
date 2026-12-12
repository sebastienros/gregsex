#nullable enable
using GregsEx.Flavors.XmlIntegration;

namespace GregsEx.Execution.Compiled;

// The kernel tier of the Xml interpreter: the plan, run by interpreted kernels Auto attaches. No code is generated.
internal static class XmlCompiledBackend
{
    internal static bool TryCreate(XmlWorkspaceExecutor interpreter, out XmlCompiledExecutor? executor, out string reason, long maxAdditionalBytes = long.MaxValue)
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
    internal static bool TryPlan(XmlWorkspaceExecutor interpreter, out CoreKernelPlan? plan, out string reason)
        => SourcePlanner.PlanXml(interpreter.Inner.Program, out plan, out reason);
}
