#nullable enable
using System.ComponentModel;
using GregsEx.Contracts.Acceleration;
using GregsEx.Execution.Compiled;
using GregsEx.Flavors.Oniguruma;

namespace GregsEx;

/// <summary>An immutable Oniguruma pattern; share it across threads and create a workspace per thread.</summary>
public sealed class OnigurumaPattern
{
    internal OnigProgram Program { get; }

    internal RegexMatchLimits MatchLimits { get; }

    // The pattern text and compile options, which the kernel planner re-analyses.
    internal string Source { get; }
    internal OnigurumaCompileOptions CompileOptions { get; }

    // Kernels over the lowered plan (interpreted ones Auto attaches, or source-generated ones), or null: the matcher then
    // serves every search. Null in _kernels while Auto's are still to be planned: the first search that may run them
    // plans them once (see ResolveKernels), so a parse, or a pattern a scanner never reaches, pays nothing for planning.
    private Kernels? _kernels;
    private readonly bool _generated;

    private sealed class Kernels(CoreKernel? plain, CoreKernel? capture, CoreMatchAtKernel? matchAt)
    {
        internal static readonly Kernels None = new(null, null, null);
        internal CoreKernel? Plain { get; } = plain;
        internal CoreKernel? Capture { get; } = capture;
        internal CoreMatchAtKernel? MatchAt { get; } = matchAt;
    }

    internal CoreKernel? PlainKernel => (Volatile.Read(ref _kernels) ?? ResolveKernels()).Plain;
    internal CoreKernel? CaptureKernel => (Volatile.Read(ref _kernels) ?? ResolveKernels()).Capture;
    internal CoreMatchAtKernel? MatchAtKernel => (Volatile.Read(ref _kernels) ?? ResolveKernels()).MatchAt;
    internal CoreMatchAtKernel? GeneratedMatchAtKernel => _generated ? Volatile.Read(ref _kernels)?.MatchAt : null;

    // Whether kernels (interpreted or generated) run this pattern's searches in front of the matcher. Plans Auto's kernels
    // if they are still to be planned.
    internal bool HasKernels => PlainKernel is not null;

    // Whether the kernels are settled: false only while Auto's are still to be planned. For tests.
    internal bool KernelsPlanned => Volatile.Read(ref _kernels) is not null;

    // Planning is deterministic, so concurrent first uses agree; the first to publish wins.
    private Kernels ResolveKernels()
    {
        var kernels = OnigCompiledSearch.TryCreateKernels(this, out var plain, out var capture, out var matchAt, out _)
            ? new Kernels(plain, capture, matchAt)
            : Kernels.None;
        return Interlocked.CompareExchange(ref _kernels, kernels, null) ?? kernels;
    }

    /// <summary>The syntax and data identity.</summary>
    public OnigurumaProfile Profile { get; }

    /// <summary>The number of captures including group zero.</summary>
    public int GroupCount => Program.GroupCount;

    /// <summary>
    /// Compiled when kernels the source generator emitted run the searches; otherwise Interpreted, including Auto's
    /// interpreted kernels, since no code is generated at run time.
    /// </summary>
    public RegexExecutionBackend ExecutionBackend => _generated ? RegexExecutionBackend.Compiled : RegexExecutionBackend.Interpreted;

    private OnigurumaPattern(OnigProgram program, OnigurumaProfile profile, string source, OnigurumaCompileOptions options)
    {
        Program = program;
        Profile = profile;
        Source = source;
        CompileOptions = options;
        MatchLimits = options.DefaultMatchLimits;
        _kernels = options.ExecutionMode == RegexExecutionMode.Auto ? null : Kernels.None;
    }

    private OnigurumaPattern(OnigurumaPattern source, CoreKernel plain, CoreKernel capture, CoreMatchAtKernel? matchAt, bool generated)
    {
        Program = source.Program;
        Profile = source.Profile;
        Source = source.Source;
        CompileOptions = source.CompileOptions;
        MatchLimits = source.MatchLimits;
        _kernels = new Kernels(plain, capture, matchAt);
        _generated = generated;
    }

    // The kernel tier on demand, whatever the options' execution mode: this pattern when it already runs kernels, else a
    // pattern with interpreted kernels. Throws NotSupportedException with the planner's reason when the pattern is not
    // lowered, so differential tests and benchmarks can tell an ineligible pattern from a kernel-backed one.
    internal OnigurumaPattern WithInterpretedKernels()
    {
        if (PlainKernel is not null)
        {
            return this;
        }

        if (!OnigCompiledSearch.TryCreateKernels(this, out var plain, out var capture, out var matchAt, out var reason))
        {
            throw new NotSupportedException(reason);
        }

        return new(this, plain!, capture!, matchAt, generated: false);
    }

    /// <summary>
    /// Wraps kernels emitted by the GregsEx source generator in place of Auto's interpreted kernels. The kernels must have
    /// been generated for this exact pattern and profile; the source generator guarantees that, and a kernel generated by a
    /// different generator/library revision is ignored (this pattern is returned). Needs no runtime code generation and is
    /// compatible with trimming and NativeAOT.
    /// </summary>
    /// <exception cref="NotSupportedException">The pattern already has generated kernels.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public OnigurumaPattern WithGeneratedKernels(ulong fingerprint, CoreKernel plain, CoreKernel capture)
        => WithGeneratedKernelsCore(fingerprint, plain, capture, matchAt: null);

    /// <summary>
    /// Wraps whole-search and single-start kernels emitted by the GregsEx source generator in place of Auto's interpreted
    /// kernels. The kernels must have been generated for this exact pattern and profile; the source generator guarantees
    /// that, and a kernel generated by a different generator/library revision is ignored (this pattern is returned). Needs
    /// no runtime code generation and is compatible with trimming and NativeAOT.
    /// </summary>
    /// <exception cref="NotSupportedException">The pattern already has generated kernels.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public OnigurumaPattern WithGeneratedKernels(ulong fingerprint, CoreKernel plain, CoreKernel capture, CoreMatchAtKernel matchAt)
    {
        ArgumentNullException.ThrowIfNull(matchAt);
        return WithGeneratedKernelsCore(fingerprint, plain, capture, matchAt);
    }

    private OnigurumaPattern WithGeneratedKernelsCore(ulong fingerprint, CoreKernel plain, CoreKernel capture, CoreMatchAtKernel? matchAt)
    {
        ArgumentNullException.ThrowIfNull(plain);
        ArgumentNullException.ThrowIfNull(capture);
        if (_generated)
        {
            throw new NotSupportedException("This pattern already has generated kernels.");
        }

        if (!OnigKernelPlan.TryPlan(Source, Profile, CompileOptions.Limits, LoweringLimits.Default, out var plan, out _, out _)
            || plan is null || plan.Fingerprint() != fingerprint)
        {
            return this;
        }

        return new(this, plain, capture, matchAt, generated: true);
    }

    /// <summary>Parses a pattern, throwing <see cref="RegexParseException"/> on a diagnostic.</summary>
    public static OnigurumaPattern Parse(string pattern, OnigurumaProfile? profile = null, OnigurumaCompileOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        if (!TryParse(pattern, profile ?? RegexProfiles.Oniguruma, out var result, out var diagnostic, options))
        {
            throw new RegexParseException(diagnostic);
        }

        return result!;
    }

    /// <summary>Parses UTF-16 pattern units without retaining the borrowed source.</summary>
    public static bool TryParse(ReadOnlySpan<char> pattern, OnigurumaProfile profile, out OnigurumaPattern? result,
        out RegexDiagnostic diagnostic, OnigurumaCompileOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        options ??= new OnigurumaCompileOptions();
        result = null;
        diagnostic = default;
        var flags = profile.Options;
        var inline = OnigInlineOptions.None;
        if ((flags & OnigurumaOptions.IgnoreCase) != 0)
        {
            inline |= OnigInlineOptions.IgnoreCase;
        }

        if ((flags & OnigurumaOptions.Multiline) != 0)
        {
            inline |= OnigInlineOptions.DotAll;
        }

        if ((flags & OnigurumaOptions.Extended) != 0)
        {
            inline |= OnigInlineOptions.Extended;
        }

        try
        {
            var source = pattern.ToString();
            var program = OnigCompiler.Compile(source, inline,
                (flags & OnigurumaOptions.CaptureGroup) != 0, (flags & OnigurumaOptions.DontCaptureGroup) != 0, options.Limits);
            // Auto's interpreted kernels are planned on first use, not here.
            result = new OnigurumaPattern(program, profile, source, options);
            return true;
        }
        catch (OnigSyntaxException e)
        {
            diagnostic = new RegexDiagnostic(e.Code, e.Offset, e.Length, RegexOffsetUnit.Utf16CodeUnits, e.Message);
            return false;
        }
    }

    /// <summary>The group numbers with this name, in pattern order; empty when none.</summary>
    public ReadOnlySpan<int> GetGroupNumbers(ReadOnlySpan<char> name)
    {
        var numbers = new List<int>();
        var names = Program.GroupNames;
        for (var g = 1; g < names.Length; g++)
        {
            if (names[g] is { } n && name.SequenceEqual(n))
            {
                numbers.Add(g);
            }
        }
        return numbers.ToArray();
    }

    /// <summary>The name of a group, or null.</summary>
    public string? GetGroupName(int number)
        => (uint)number < (uint)Program.GroupNames.Length ? Program.GroupNames[number] : null;

    /// <summary>Creates an exclusively owned, reusable workspace.</summary>
    public OnigurumaWorkspace CreateWorkspace() => new(this);

    /// <summary>
    /// Whether the pattern matches anywhere; throws <see cref="RegexExecutionException"/> on a limit. A convenience
    /// that creates a workspace per call: reuse <see cref="CreateWorkspace"/> for repeated searches.
    /// </summary>
    public bool IsMatch(ReadOnlySpan<char> input)
    {
        // One search: the matcher alone, without allocating a kernel stack (see RegexPattern.OneShotCapacity).
        var status = new OnigurumaWorkspace(this, kernels: false).IsMatch(input);
        if (status == RegexSearchStatus.LimitExceeded)
        {
            throw new RegexExecutionException(new RegexExecutionFailure(RegexExecutionFailureCode.WorkLimitExceeded, 0, 0));
        }

        return status == RegexSearchStatus.Match;
    }
}
