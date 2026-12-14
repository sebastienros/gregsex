#nullable enable
using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GregsEx.Contracts;

namespace GregsEx.Execution.Compiled;

// A match kernel: CoreKernelInterpreter running a CoreKernelPlan, or C# the source generator emitted from the same plan.
// Pure function of its span arguments: no workspace, budget or subject capture.
// Returns CoreKernelResult codes; caps receives group offsets (2 ints per group, -1 = unset) when captures are tracked,
// otherwise only slots 0 and 1. work receives the kernel's own step count in every case. guard carries the operation's
// cancellation token and deadline; the kernel polls it every few hundred work units at start/backtrack points.
/// <summary>
/// A match kernel emitted by the GregsEx source generator. Not intended to be called or implemented by hand: it is a pure
/// function of its span arguments that returns kernel result codes and publishes capture offsets, the stack scratch and
/// its own work count through the arguments.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate int CoreKernel(ReadOnlySpan<char> input, int startAt, Span<int> caps, Span<int> stack, long maxSteps, ref long work, ref KernelGuard guard);

/// <summary>
/// A single-start match kernel emitted by the GregsEx source generator. Not intended to be called or implemented by
/// hand: attempts one match at <paramref name="pos"/> with search start <paramref name="searchStart"/>, returning kernel
/// result codes and publishing capture offsets, the stack scratch, its own work count and any ruled-out leading-run end.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate int CoreMatchAtKernel(
    ReadOnlySpan<char> input,
    int pos,
    int searchStart,
    Span<int> caps,
    Span<int> stack,
    long maxSteps,
    ref long work,
    ref KernelGuard guard,
    out int leadingEnd);

internal static class CoreKernelResult
{
    internal const int Match = 1;
    internal const int NoMatch = 0;
    internal const int StackExhausted = -1;
    internal const int SurrogateEncountered = -2; // UnicodeScalars subject whose surrogates the kernel does not model
    internal const int StepBudgetExceeded = -3;
    internal const int Cancelled = -4;
    internal const int TimedOut = -5;
}

// Cooperative cancellation/deadline polling for kernels. The guard holds a copy of the operation's RunBudget and asks it
// for a zero-unit checkpoint, so timeout and cancellation semantics are exactly the interpreter's. The clock is read only
// when a deadline or token exists, once per RunBudget.ClockStride work units. A kernel compares its work counter with
// NextPoll (long.MaxValue when nothing needs enforcing) so the unconstrained hot path costs one comparison.
/// <summary>
/// Cooperative cancellation and deadline polling for generated kernels. A kernel compares its work counter with
/// <see cref="NextPoll"/> and calls <see cref="Poll"/> when it is reached.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public struct KernelGuard
{
    /// <summary>The work count at which the kernel must next call <see cref="Poll"/>; <see cref="long.MaxValue"/> when nothing is enforced.</summary>
    public long NextPoll;
    private RunBudget _budget;

    internal KernelGuard(in RunBudget budget)
    {
        _budget = budget;
        NextPoll = budget.IsUnconstrained(0) ? long.MaxValue : 0;
    }

    // The guard of a search's own budget. The copy polls with timestamps of its own, so a deferred timeout is begun on
    // the original first; otherwise the copy would begin it alone and the interpreter, if the kernel gives up, again.
    internal static KernelGuard Start(ref RunBudget budget)
    {
        budget.StartDeadline();
        return new KernelGuard(budget);
    }

    internal static KernelGuard None => new() { NextPoll = long.MaxValue };

    /// <summary>Checks cancellation and the deadline; returns 0 to continue or a negative kernel result code to return.</summary>
    /// <param name="work">The kernel's current work count.</param>
    public int Poll(long work)
    {
        if (!_budget.TryChargeAt(0, 0, Stopwatch.GetTimestamp(), out var failure))
        {
            return failure.Code == RegexExecutionFailureCode.Cancelled ? CoreKernelResult.Cancelled : CoreKernelResult.TimedOut;
        }

        NextPoll = work + RunBudget.ClockStride;
        return 0;
    }
}

// Span helpers the kernel interpreter calls.
internal static class CoreKernelHelpers
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static char At(ReadOnlySpan<char> s, int i) => Unsafe.Add(ref MemoryMarshal.GetReference(s), i);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Get(Span<int> s, int i) => Unsafe.Add(ref MemoryMarshal.GetReference(s), i);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Set(Span<int> s, int i, int v) => Unsafe.Add(ref MemoryMarshal.GetReference(s), i) = v;
    internal static int Length(Span<int> s) => s.Length;
    internal static int Poll(ref KernelGuard guard, long work) => guard.Poll(work);

    internal static int IndexOfAny(ReadOnlySpan<char> s, int from, SearchValues<char> values)
    {
        var r = s.Slice(from).IndexOfAny(values);
        return r < 0 ? -1 : r + from;
    }

    internal static int IndexOfAnyExcept(ReadOnlySpan<char> s, int from, SearchValues<char> values)
    {
        var r = s.Slice(from).IndexOfAnyExcept(values);
        return r < 0 ? -1 : r + from;
    }

    internal static int LastIndexOfAny(ReadOnlySpan<char> s, int from, SearchValues<char> values)
    {
        var r = s.Slice(from).LastIndexOfAny(values);
        return r < 0 ? -1 : r + from;
    }

    // The last position in [from, to) holding one of values (or, except, a non-ASCII unit or an ASCII unit outside values).
    internal static int LastInRange(ReadOnlySpan<char> s, int from, int to, SearchValues<char> values)
    {
        var r = s.Slice(from, to - from).LastIndexOfAny(values);
        return r < 0 ? -1 : r + from;
    }

    internal static int LastInRangeExcept(ReadOnlySpan<char> s, int from, int to, SearchValues<char> values)
    {
        var r = s.Slice(from, to - from).LastIndexOfAnyExcept(values);
        return r < 0 ? -1 : r + from;
    }

    internal static bool HasAnySurrogate(ReadOnlySpan<char> s) => GregsEx.Text.SurrogateSearch.IndexOfAny(s) >= 0;

    internal static int IndexOfPrefix(ReadOnlySpan<char> s, int from, string text)
    {
        var r = s.Slice(from).IndexOf(text.AsSpan(), StringComparison.Ordinal);
        return r < 0 ? -1 : r + from;
    }

    // The last occurrence of text at or after from, or -1.
    internal static int LastIndexOfLiteral(ReadOnlySpan<char> s, int from, string text)
    {
        var r = s.Slice(from).LastIndexOf(text.AsSpan(), StringComparison.Ordinal);
        return r < 0 ? -1 : r + from;
    }

    // Runs stop at lim, the consumption limit (the input's end, or an enclosing look-behind's position).
    internal static int RunEnd(ReadOnlySpan<char> s, int from, int lim, SearchValues<char> accepted)
    {
        var r = s.Slice(from, lim - from).IndexOfAnyExcept(accepted);
        return r < 0 ? lim : r + from;
    }

    internal static int RunEndNegated(ReadOnlySpan<char> s, int from, int lim, SearchValues<char> rejected)
    {
        var r = s.Slice(from, lim - from).IndexOfAny(rejected);
        return r < 0 ? lim : r + from;
    }

    internal static bool Equals(ReadOnlySpan<char> s, int at, int lim, string text)
        => lim - at >= text.Length && s.Slice(at, text.Length).SequenceEqual(text.AsSpan());

    internal static bool HasSurrogate(ReadOnlySpan<char> s, int from, int to)
        => GregsEx.Text.SurrogateSearch.IndexOfAny(s.Slice(from, to - from)) >= 0;
}
