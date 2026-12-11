#nullable enable
using System.ComponentModel;
using GregsEx.Contracts;
using GregsEx.Contracts.Acceleration;
using GregsEx.Execution.Compiled;
using GregsEx.Execution.Thompson;
using GregsEx.Flavors.EcmaScript.Integration;
using GregsEx.Flavors.Pcre2.Integration;
using GregsEx.Flavors.Posix.Integration;
using GregsEx.Flavors.XmlIntegration;

namespace GregsEx;

public sealed partial class RegexPattern
{
    // Generated kernels are static code; the wrapper and its references are charged as a fixed amount.
    private const long GeneratedKernelBytes = 4096;

    // A pattern whose kernels are already chosen: interpreted ones forced by WithInterpretedKernels, or generated ones.
    private RegexPattern(RegexPattern source, IRegularExecutor executor, long kernelBytes)
    {
        _interpreter = source._interpreter;
        _baseRetained = source._baseRetained;
        _resolution = new(executor, kernelBytes);
        Profile = source.Profile;
        InputKind = source.InputKind;
        MatchLimits = source.MatchLimits;
        GroupCount = source.GroupCount;
    }

    // Whether kernels (interpreted or generated) run this pattern's searches in front of the flavor interpreter. Plans
    // Auto's kernels if they are still to be planned.
    internal bool HasKernels => Executor is IKernelExecutor;

    // Whether the executor is settled: false only while Auto's kernels are still to be planned. For tests.
    internal bool KernelsPlanned => Volatile.Read(ref _resolution) is not null;

    // The bytes the plan limits leave for Auto's kernels: none outside Auto, for non-UTF-16 input, or when the plan
    // already uses the limit up.
    private static long KernelRoom(RegexCompileOptions options, long retainedBytes)
        => options.ExecutionMode != RegexExecutionMode.Auto || options.InputKind != RegexInputKind.Utf16
            ? 0
            : Math.Max(0, Math.Min(options.Limits.MaxPlanBytes, options.Limits.MaxCompileMemoryBytes) - retainedBytes);

    // Auto's kernel tier, planned once on first need: interpreted kernels for a plan the kernel planner lowers, within the
    // plan-memory limit. Ineligibility is not an error: the flavor executor (with its semantic accelerators) then serves
    // every search. Planning is deterministic, so concurrent first uses agree; the first to publish wins.
    private Resolution Resolve()
    {
        var resolution = TryAttachKernels(_interpreter, _kernelRoom, MatchLimits.MaxWorkspaceBytes, out var kernels, out var bytes)
            ? new Resolution(kernels!, bytes)
            : new Resolution(_interpreter, 0);
        return Interlocked.CompareExchange(ref _resolution, resolution, null) ?? resolution;
    }

    private static bool TryAttachKernels(IRegularExecutor interpreter, long maxAdditionalBytes, long maxWorkspaceBytes,
        out IRegularExecutor? kernels, out long kernelBytes)
    {
        kernelBytes = 0;
        if (maxAdditionalBytes <= 0 || !TryCreateKernels(interpreter, maxAdditionalBytes, out kernels, out _))
        {
            kernels = null;
            return false;
        }

        // The kernels' backtrack stack lives in the workspace: when the pattern's own workspace limit cannot hold even a
        // boolean workspace with it, the kernels could never run, and requiring the stack would only make workspaces
        // that the interpreter fits in fail. The pattern then keeps its interpreter.
        try
        {
            if (RegexWorkspace.MetadataBytes + kernels!.GetRequiredCapacity(SearchOperation.Boolean).RequiredBytes > maxWorkspaceBytes)
            {
                kernels = null;
                return false;
            }
        }
        catch (OverflowException)
        {
            kernels = null;
            return false;
        }

        kernelBytes = ((IKernelExecutor)kernels).KernelBytes;
        return true;
    }

    // The flavor interpreter's own reservation, without the kernels' backtrack stack. May throw OverflowException.
    internal RegexWorkspaceCapacity InterpreterCapacity(SearchOperation operation) => _interpreter.GetRequiredCapacity(operation);

    // A workspace for one search (the allocating conveniences): the interpreter's reservation alone, and searches that
    // go straight to it. A kernel stack allocated for a single search costs more than the kernels save on it, and such
    // a search never plans Auto's kernels.
    internal RegexWorkspace CreateOneShotWorkspace(SearchOperation operation)
    {
        RegexWorkspaceCapacity capacity;
        try
        {
            capacity = InterpreterCapacity(operation);
        }
        catch (OverflowException)
        {
            throw new RegexExecutionException(new(RegexExecutionFailureCode.WorkspaceCapacityExceeded, 0, 0));
        }

        // The same admission CreateWorkspace applies.
        if (RegexWorkspace.MetadataBytes + capacity.RequiredBytes > MatchLimits.MaxWorkspaceBytes)
        {
            throw new RegexExecutionException(new(RegexExecutionFailureCode.WorkspaceLimitExceeded, 0, 0));
        }

        return new(this, new(capacity), interpreterOnly: true);
    }

    private static bool TryCreateKernels(IRegularExecutor executor, long maxAdditionalBytes, out IRegularExecutor? kernels, out string reason)
    {
        kernels = null;
        switch (executor)
        {
            case ThompsonExecutor thompson:
                {
                    var created = CompiledBackend.TryCreate(thompson, out var core, out reason, maxAdditionalBytes);
                    kernels = core;
                    return created;
                }
            case EcmaWorkspaceExecutor ecma:
                {
                    var created = EcmaCompiledBackend.TryCreate(ecma, out var e, out reason, maxAdditionalBytes);
                    kernels = e;
                    return created;
                }
            case XmlWorkspaceExecutor xml:
                {
                    var created = XmlCompiledBackend.TryCreate(xml, out var x, out reason, maxAdditionalBytes);
                    kernels = x;
                    return created;
                }
            case Pcre2WorkspaceExecutor pcre2:
                {
                    var created = Pcre2CompiledBackend.TryCreate(pcre2, out var p, out reason, maxAdditionalBytes);
                    kernels = p;
                    return created;
                }
            case PosixWorkspaceExecutor:
                // POSIX requires leftmost-longest matches with POSIX subexpression rules; the kernel is leftmost-first
                // (for a|ab on "ab" it yields "a", POSIX yields "ab"), so it cannot preserve the semantics.
                reason = "POSIX patterns have no kernels: leftmost-longest semantics are not modelled by the kernel.";
                return false;
            default:
                reason = "The pattern already has kernels.";
                return false;
        }
    }

    // The kernel tier on demand, whatever the pattern's execution mode: this pattern when it already runs kernels, else a
    // pattern with interpreted kernels. Throws NotSupportedException with the planner's reason when the pattern is not
    // lowered, so differential tests and benchmarks can tell an ineligible pattern from a kernel-backed one.
    internal RegexPattern WithInterpretedKernels()
    {
        if (Executor is IKernelExecutor)
        {
            return this;
        }

        if (!TryCreateKernels(_interpreter, long.MaxValue, out var kernels, out var reason))
        {
            throw new NotSupportedException(reason);
        }

        return new(this, kernels!, ((IKernelExecutor)kernels!).KernelBytes);
    }

    /// <summary>
    /// Wraps kernels emitted by the GregsEx source generator in the executor that also runs Auto's interpreted kernels, so
    /// admission, limits, cancellation, timeouts and the interpreter fallback are shared. The kernels must have been
    /// generated for this exact pattern, profile and options; the source generator guarantees that. Needs no runtime code
    /// generation and is compatible with trimming and NativeAOT.
    /// </summary>
    /// <remarks>
    /// <paramref name="fingerprint"/> identifies the kernel plan the generator emitted code for. If this library derives a
    /// different plan (a generator/library revision mismatch), this pattern is returned unchanged, so a stale generated
    /// kernel can never produce wrong results; <see cref="ExecutionBackend"/> then reports Interpreted.
    /// </remarks>
    /// <exception cref="NotSupportedException">The pattern's flavor has no kernels, or it already has generated kernels.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public RegexPattern WithGeneratedKernels(ulong fingerprint, CoreKernel plain, CoreKernel capture)
    {
        ArgumentNullException.ThrowIfNull(plain);
        ArgumentNullException.ThrowIfNull(capture);
        if (_interpreter is PosixWorkspaceExecutor)
        {
            throw new NotSupportedException("POSIX patterns have no kernels.");
        }

        if (Volatile.Read(ref _resolution)?.Executor is IKernelExecutor { Generated: true })
        {
            throw new NotSupportedException("This pattern already has generated kernels.");
        }

        // Planned from the flavor executor: binding generated kernels never plans Auto's interpreted ones.
        if (!KernelPlanner.TryPlan(_interpreter, out var plan, out _) || plan!.Fingerprint() != fingerprint)
        {
            return this;
        }

        return _interpreter switch
        {
            ThompsonExecutor interpreter => new(this, new CompiledRegularExecutor(new ThompsonExecutor(interpreter.Program, AcceleratorSwitches.Semantic), plain, capture) { Generated = true }, GeneratedKernelBytes),
            EcmaWorkspaceExecutor ecma => new(this, new EcmaCompiledExecutor(ecma, plain, capture) { Generated = true }, GeneratedKernelBytes),
            XmlWorkspaceExecutor xml => new(this, new XmlCompiledExecutor(xml, plain, capture) { Generated = true }, GeneratedKernelBytes),
            Pcre2WorkspaceExecutor pcre2 => new(this, new Pcre2CompiledExecutor(pcre2, plain, capture) { Generated = true }, GeneratedKernelBytes),
            _ => throw new NotSupportedException("This pattern's flavor has no kernels.")
        };
    }
}
