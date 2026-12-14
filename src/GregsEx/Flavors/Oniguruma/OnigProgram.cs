#nullable enable
using System.Buffers;
using System.Runtime.CompilerServices;

namespace GregsEx.Flavors.Oniguruma;

// Instruction opcodes; operands follow the opcode in OnigProgram.Code (see OnigCompiler for each layout).
internal static class Op
{
    internal const int Match = 0, Char = 1, CharIC2 = 2, Str = 3, Set = 4, SetUnit = 5, AnyNL = 6, Any = 7,
        Anchor = 8, Keep = 9, Jmp = 10, Split = 11, Alt = 12, Run = 13, SaveOpen = 14, SaveClose = 15,
        RetIfCalled = 16, LoopInit = 17, LoopHead = 18, LoopTail = 19, AtomicStart = 20, AtomicEnd = 21,
        LookStart = 22, LookEnd = 23, BehindStart = 24, BehindEnd = 25, AssertSet = 26, AssertStr = 27,
        Backref = 28, Call = 29, CondRef = 30, CondStart = 31, CondEnd = 32, Absent = 33, Fail = 34,
        SplitLazy = 35, AssertLiterals = 37, JmpBack = 38, AltSwitch = 39;
}

// The item a Run instruction repeats.
internal static class RunItem
{
    internal const int Char = 0, Set = 1, SetUnit = 2, AnyNL = 3, Any = 4;
}

// The ASCII units a node can start with, whether it can start above ASCII, whether it can match empty (and then
// says nothing about the next unit), and whether it can match at the end of the input (end anchors in follow sets).
internal readonly record struct OnigStartBits(ulong Low, ulong High, bool NonAscii, bool Empty, bool End = false)
{
    internal static readonly OnigStartBits Any = new(ulong.MaxValue, ulong.MaxValue, true, true, true);
    internal static readonly OnigStartBits None = new(0, 0, false, false);
    internal static readonly OnigStartBits EmptyOnly = new(0, 0, false, true);

    internal OnigStartBits Union(OnigStartBits other)
        => new(Low | other.Low, High | other.High, NonAscii || other.NonAscii, Empty || other.Empty, End || other.End);

    internal OnigStartBits Intersect(OnigStartBits other)
        => new(Low & other.Low, High & other.High, NonAscii && other.NonAscii, false, End && other.End);

    internal bool IsAny => Empty || (Low == ulong.MaxValue && High == ulong.MaxValue && NonAscii);

    // Whether no unit can start both: a greedy run of one followed by the other never needs to give units back.
    internal bool DisjointUnits(OnigStartBits other)
        => (Low & other.Low) == 0 && (High & other.High) == 0 && !(NonAscii && other.NonAscii);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool CanStartWith(int c)
        => Empty || (c < 0 ? End : c < 128 ? ((c < 64 ? Low : High) & (1UL << c)) != 0 : NonAscii);

    // When the searched ASCII units (members when !except, non-members when except) form one contiguous range [lo..hi]
    // of two or more units, returns (lo << 8) | hi; otherwise 0. On .NET 8+, SearchValues<char>.LastIndexOfAny and
    // LastIndexOfAnyExcept on a contiguous range route through SpanHelpers.LastIndexOfAnyInRange<char>, which allocates
    // 96 bytes per call before Dynamic PGO (or permanently with tiered compilation disabled); searching the same range
    // over ushort allocates nothing.
    internal ushort ContiguousAsciiRange(bool except)
    {
        var loBits = except ? ~Low : Low;
        var hiBits = except ? ~High : High;
        var count = System.Numerics.BitOperations.PopCount(loBits) + System.Numerics.BitOperations.PopCount(hiBits);
        if (count < 2)
        {
            return 0;
        }

        var lo = loBits != 0
            ? System.Numerics.BitOperations.TrailingZeroCount(loBits)
            : 64 + System.Numerics.BitOperations.TrailingZeroCount(hiBits);
        var hi = lo + count - 1;
        var expLo = lo >= 64 ? 0UL : hi >= 63 ? ~0UL << lo : ((1UL << (hi - lo + 1)) - 1) << lo;
        var expHi = 0UL;
        if (hi >= 64)
        {
            var hLo = lo > 64 ? lo - 64 : 0;
            var hCount = hi - (64 + hLo) + 1;
            expHi = hCount == 64 ? ~0UL : ((1UL << hCount) - 1) << hLo;
        }

        return loBits == expLo && hiBits == expHi ? (ushort)((lo << 8) | hi) : (ushort)0;
    }
}

internal enum OnigStartAnchor : byte { None, BufferStart, SearchStart, LineStart }

// An immutable compiled pattern: instructions, sets, literals and the search prefilters.
internal sealed class OnigProgram
{
    internal required int[] Code { get; init; }
    internal required OnigCharSet[] Sets { get; init; }
    // Per set: a negated class, which takes a truncated high surrogate at the end of the text as one unit.
    internal bool[] IncompleteSets { get; init; } = [];
    internal required string Literals { get; init; }
    internal required OnigStartBits[] Bits { get; init; }
    // Per Bits entry that can fail: the ASCII units it admits (BitsBackExcept false) or, when it admits every non-ASCII
    // unit, those it does not (true), so a greedy run gives units back to where the follow can start in one search.
    internal SearchValues<char>?[] BitsBack { get; init; } = [];
    internal bool[] BitsBackExcept { get; init; } = [];
    internal ushort[] BitsBackRange { get; init; } = [];
    // Including group zero.
    internal required int GroupCount { get; init; }
    internal required int LoopCount { get; init; }
    internal required bool UsesCalls { get; init; }
    internal required string?[] GroupNames { get; init; }

    internal required OnigStartAnchor StartAnchor { get; init; }
    internal required OnigStartBits StartBits { get; init; }
    // Units a match can start with when StartBits excludes some: IndexOfAny over FirstUnits, or, when non-ASCII units
    // can start one too, IndexOfAnyExcept over the ASCII units that cannot.
    internal SearchValues<char>? FirstUnits { get; init; }
    internal SearchValues<char>? NotFirstAscii { get; init; }
    // ASCII units one of which precedes every match start (a leading look-behind such as (?<=^|[\t &;])), with
    // PrecededAtStart when a match may also start at the start of the input; null when unknown.
    internal SearchValues<char>? PrecededBy { get; init; }
    internal bool PrecededAtStart { get; init; }
    // A case-sensitive literal every match starts with (after zero-width assertions), two units or more.
    internal string? Prefix { get; init; }
    // A case-sensitive literal every match contains.
    internal string? Required { get; init; }
    // Units of which every match contains one (at or after its start), when no literal is required: IndexOfAny over
    // RequiredUnits, or IndexOfAnyExcept over the ASCII units outside a set that also admits non-ASCII units.
    internal SearchValues<char>? RequiredUnits { get; init; }
    internal SearchValues<char>? NotRequiredAscii { get; init; }
    internal ushort RequiredRange { get; init; }
    internal bool HasRequired => Required is not null || RequiredUnits is not null || NotRequiredAscii is not null;
    internal required int MinLength { get; init; }
    // Whether \G occurs: a result then depends on the search start, not only on the match position.
    internal bool UsesSearchStart { get; init; }
    // Whether \K occurs: a match may then report a start other than the one it was attempted at, even an earlier one.
    internal bool UsesKeep { get; init; }
    internal bool UsesBehind { get; init; }
    internal int ExactLiteralLength { get; init; }
    internal byte ExactLiteralGroups { get; init; }
    // The pc of an unbounded greedy or possessive run every match starts with (after SaveOpen), or -1. When an
    // attempt at s fails after that run reached e, every start in (s, e] fails too: its run reaches the same e and
    // tries a subset of the same continuations, so the search resumes after e (as Oniguruma does).
    internal int LeadingRun { get; init; } = -1;
    internal OnigLiteralTable[] Tables { get; init; } = [];
    // Per AltSwitch: the pc to continue at for each unit class (OnigCompiler.AltSwitchBranches), -1 to fail.
    internal int[][] AltSwitches { get; init; } = [];
    // Per pc, the failure-memo slot of a backtrack resume point, -1 for one inside a called group, look-around or atomic
    // group, or null when the memo does not apply (see OnigCompiler.MemoSlots).
    internal short[]? MemoSlots { get; init; }
    internal int MemoSlotCount { get; init; }
    // Whether every resume point has a slot, so the memo bounds the whole search.
    internal bool MemoComplete { get; init; }

    internal const int MaxCallDepth = 20;

    // Per called group, the groups whose open start a call saves and its return restores (the group and those it
    // contains), so a recursive call does not move the start of the enclosing instance; empty for other groups.
    internal int[][] CallSaves { get; init; } = [];
    internal int CallSaveMax { get; init; }
    // Per loop with a nullable body containing groups, those groups: an empty iteration ends the loop only when it
    // changed none of their captures (Oniguruma's EMPTY_CHECK_END_MEMST).
    internal int[][] LoopGroups { get; init; } = [];
    internal int SnapshotCount { get; init; }

    // An estimate of the retained bytes RegexCompileLimits.MaxPlanBytes bounds; interned sets count in full.
    internal long PlanBytes()
    {
        var bytes = 4L * Code.Length + 2L * Literals.Length + 32L * Bits.Length + 4L * RegisterCount;
        foreach (var set in Sets)
        {
            bytes += 64 + 4L * set.Ranges.Length;
        }

        foreach (var table in Tables)
        {
            bytes += table.Bytes;
        }

        bytes += 4L * OnigCompiler.AltSwitchKeys * AltSwitches.Length;

        foreach (var name in GroupNames)
        {
            bytes += 8 + 2L * (name?.Length ?? 0);
        }

        bytes += 2L * (MemoSlots?.Length ?? 0);
        foreach (var saves in CallSaves)
        {
            bytes += 4L * saves.Length;
        }

        foreach (var groups in LoopGroups)
        {
            bytes += 4L * (groups?.Length ?? 0);
        }

        return bytes;
    }

    // Class intervals across the distinct sets, which RegexCompileLimits.MaxClassRanges bounds.
    internal long ClassRanges()
    {
        var ranges = 0L;
        foreach (var set in Sets)
        {
            ranges += set.Ranges.Length / 2;
        }

        return ranges;
    }

    // Register layout: per group start and end, per group open start, keep start, call depth, loop bank base, the
    // consumption limit (the position of an enclosing look-behind: its body cannot consume past it), the call frames
    // (group, return, saved open starts) and one bank of loop registers (count and start per loop, then the capture
    // snapshots) per call level.
    internal int OpenBase => 2 * GroupCount;
    internal int KeepRegister => 3 * GroupCount;
    internal int DepthRegister => 3 * GroupCount + 1;
    internal int BankRegister => 3 * GroupCount + 2;
    internal int LimitRegister => 3 * GroupCount + 3;
    internal int FrameBase => 3 * GroupCount + 4;
    internal int FrameSize => 2 + CallSaveMax;
    internal int FirstBank => FrameBase + (UsesCalls ? FrameSize * MaxCallDepth : 0);
    internal int LoopBankSize => 2 * LoopCount + SnapshotCount;
    internal int RegisterCount => FirstBank + LoopBankSize * (UsesCalls ? MaxCallDepth + 1 : 1);
}

// The literals of a look-around over alternatives such as (?<=^until| until|\tuntil) or (?!nocorrect |readonly$):
// each literal may require a line start before it (^) or a line end after it ($). Literals are bucketed by the unit
// next to the assertion's position (the first unit ahead, the last unit behind), so a test reads one bucket.
internal sealed class OnigLiteralTable
{
    internal const byte LineStartBefore = 1, LineEndAfter = 2;
    private const int NonAsciiKey = 128, EmptyKey = 129;

    private readonly string[] _literals;
    private readonly byte[] _anchors;
    private readonly int[][] _buckets;

    // Retained bytes: the literals, their anchors and the bucket index.
    internal long Bytes
    {
        get
        {
            var bytes = (long)_anchors.Length;
            foreach (var literal in _literals)
            {
                bytes += 24 + 2L * literal.Length;
            }

            foreach (var bucket in _buckets)
            {
                bytes += 24 + 4L * (bucket?.Length ?? 0);
            }

            return bytes;
        }
    }

    internal OnigLiteralTable(IReadOnlyList<(string Literal, byte Anchors)> entries, bool behind)
    {
        _literals = entries.Select(e => e.Literal).ToArray();
        _anchors = entries.Select(e => e.Anchors).ToArray();
        var lists = new List<int>[130];
        for (var i = 0; i < lists.Length; i++)
        {
            lists[i] = [];
        }

        for (var i = 0; i < _literals.Length; i++)
        {
            var literal = _literals[i];
            var key = literal.Length == 0 ? EmptyKey : behind ? literal[^1] : literal[0];
            lists[key < 128 || key == EmptyKey ? key : NonAsciiKey].Add(i);
        }
        _buckets = lists.Select(l => l.ToArray()).ToArray();
    }

    internal int Count => _literals.Length;

    internal bool Matches(ReadOnlySpan<char> input, int pos, bool behind)
    {
        var key = behind ? (pos > 0 ? input[pos - 1] : -1) : (pos < input.Length ? input[pos] : -1);
        if (key >= 0)
        {
            foreach (var i in _buckets[key < 128 ? key : NonAsciiKey])
            {
                if (Test(input, pos, i, behind))
                {
                    return true;
                }
            }
        }

        foreach (var i in _buckets[EmptyKey])
        {
            if (Test(input, pos, i, behind))
            {
                return true;
            }
        }
        return false;
    }

    private bool Test(ReadOnlySpan<char> input, int pos, int index, bool behind)
    {
        var literal = _literals[index].AsSpan();
        int start, end;
        if (behind)
        {
            if (pos < literal.Length || !input.Slice(pos - literal.Length, literal.Length).SequenceEqual(literal))
            {
                return false;
            }

            (start, end) = (pos - literal.Length, pos);
        }
        else
        {
            if (!input[pos..].StartsWith(literal))
            {
                return false;
            }

            (start, end) = (pos, pos + literal.Length);
        }

        var anchors = _anchors[index];
        if ((anchors & LineStartBefore) != 0 && !(start == 0 || (start < input.Length && input[start - 1] == '\n')))
        {
            return false;
        }

        return (anchors & LineEndAfter) == 0 || end == input.Length || input[end] == '\n';
    }
}
