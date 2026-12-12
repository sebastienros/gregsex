#nullable enable
using GregsEx.Contracts.Acceleration;

namespace GregsEx;

// Frozen mode semantics. Interpreted is the reference: no accelerator may run, which makes it the differential oracle.
// Auto, the default, may select any accelerator allowed by SwitchesFor, including the kernel tier (interpreted kernels
// over the lowered plan). No mode generates code at run time, so every mode is NativeAOT- and trim-safe; only
// source-generated kernels report RegexExecutionBackend.Compiled.
internal static class ExecutionModePolicy
{
    internal static AcceleratorSwitches SwitchesFor(RegexExecutionMode mode)
        => mode == RegexExecutionMode.Auto ? AcceleratorSwitches.All : AcceleratorSwitches.None;

    internal static RegexExecutionBackend BackendFor(AcceleratorKind kind)
        => kind == AcceleratorKind.Compiled ? RegexExecutionBackend.Compiled : RegexExecutionBackend.Interpreted;
}
