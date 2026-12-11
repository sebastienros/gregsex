#nullable enable
using GregsEx.Contracts;

namespace GregsEx.Execution.Compiled;

// An executor that runs a pattern's kernels (interpreted by CoreKernelInterpreter, or source-generated) in front of the
// flavor interpreter it falls back to for every search the kernels do not model.
internal interface IKernelExecutor
{
    IRegularExecutor Fallback { get; }

    // Whether the kernels are source-generated code, reported as the Compiled backend.
    bool Generated { get; }

    // Bytes the interpreted kernels retain, already part of the pattern's RetainedBytes; zero when generated.
    long KernelBytes { get; }
}
