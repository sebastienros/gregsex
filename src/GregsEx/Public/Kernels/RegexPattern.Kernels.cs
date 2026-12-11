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

    private RegexPattern(RegexPattern source, IRegularExecutor executor, long retainedBytes)
    {
        Executor = executor;
        Profile = source.Profile;
        InputKind = source.InputKind;
        MatchLimits = source.MatchLimits;
        GroupCount = source.GroupCount;
        RetainedBytes = retainedBytes;
    }

    // Whether kernels (interpreted or generated) run this pattern's searches in front of the flavor interpreter.
    internal bool HasKernels => Executor is IKernelExecutor;

    // Auto's kernel tier: interpreted kernels for a UTF-16 plan the kernel planner lowers, within the plan-memory limit.
    // Ineligibility is not an error: the flavor executor (with its semantic accelerators) then serves every search.
    private static IRegularExecutor TryAttachKernels(IRegularExecutor executor, RegexCompileOptions options, ref long retainedBytes)
    {
        if (options.InputKind != RegexInputKind.Utf16)
        {
            return executor;
        }

        var maxAdditionalBytes = Math.Min(options.Limits.MaxPlanBytes, options.Limits.MaxCompileMemoryBytes) - retainedBytes;
        if (maxAdditionalBytes <= 0 || !TryCreateKernels(executor, maxAdditionalBytes, out var kernels, out _))
        {
            return executor;
        }

        // The kernels' backtrack stack lives in the workspace: when the pattern's own workspace limit cannot hold even a
        // boolean workspace with it, the kernels could never run, and requiring the stack would only make workspaces
        // that the interpreter fits in fail. The pattern then keeps its interpreter.
        try
        {
            if (RegexWorkspace.MetadataBytes + kernels!.GetRequiredCapacity(SearchOperation.Boolean).RequiredBytes
                > options.DefaultMatchLimits.MaxWorkspaceBytes)
            {
                return executor;
            }
        }
        catch (OverflowException)
        {
            return executor;
        }

        retainedBytes += ((IKernelExecutor)kernels).KernelBytes;
        return kernels;
    }

    // The flavor interpreter's own reservation, without the kernels' backtrack stack. May throw OverflowException.
    internal RegexWorkspaceCapacity InterpreterCapacity(SearchOperation operation)
        => ((Executor as IKernelExecutor)?.Fallback ?? Executor).GetRequiredCapacity(operation);

    // A workspace for one search (the allocating conveniences): the interpreter's reservation alone. A kernel stack
    // allocated for a single search costs more than the kernels save on it, so such searches run the interpreter (with
    // its accelerators); the kernel executors hand any search whose workspace lacks the stack to it.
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

        if (!TryCreateKernels(Executor, long.MaxValue, out var kernels, out var reason))
        {
            throw new NotSupportedException(reason);
        }

        return new(this, kernels!, RetainedBytes + ((IKernelExecutor)kernels!).KernelBytes);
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
        if (Executor is PosixWorkspaceExecutor)
        {
            throw new NotSupportedException("POSIX patterns have no kernels.");
        }

        if (Executor is IKernelExecutor { Generated: true })
        {
            throw new NotSupportedException("This pattern already has generated kernels.");
        }

        if (!KernelPlanner.TryPlan(this, out var plan, out _) || plan!.Fingerprint() != fingerprint)
        {
            return this;
        }

        // Interpreted kernels Auto attached are replaced: their bytes leave the pattern's retained total.
        var interpreted = Executor as IKernelExecutor;
        var unwrapped = interpreted?.Fallback ?? Executor;
        var retained = RetainedBytes - (interpreted?.KernelBytes ?? 0) + GeneratedKernelBytes;
        return unwrapped switch
        {
            ThompsonExecutor interpreter => new(this, new CompiledRegularExecutor(new ThompsonExecutor(interpreter.Program, AcceleratorSwitches.Semantic), plain, capture) { Generated = true }, retained),
            EcmaWorkspaceExecutor ecma => new(this, new EcmaCompiledExecutor(ecma, plain, capture) { Generated = true }, retained),
            XmlWorkspaceExecutor xml => new(this, new XmlCompiledExecutor(xml, plain, capture) { Generated = true }, retained),
            Pcre2WorkspaceExecutor pcre2 => new(this, new Pcre2CompiledExecutor(pcre2, plain, capture) { Generated = true }, retained),
            _ => throw new NotSupportedException("This pattern's flavor has no kernels.")
        };
    }
}
