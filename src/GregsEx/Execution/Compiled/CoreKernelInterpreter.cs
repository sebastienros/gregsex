#nullable enable
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GregsEx.IR;

namespace GregsEx.Execution.Compiled;

// Runs a CoreKernelPlan without generating code, under the CoreKernel contract the source generator's emitted kernels
// share (KernelEmitter): result codes, work count, capture slots and backtrack-stack encoding are the same, so the
// kernel executors wrap either. Each plan node becomes one pre-decoded instruction whose opcode is specialized at
// construction (direction, run kind, capture tracking, start-unit dispatch), so the dispatch loop does no per-node policy
// work the emitter resolves when it writes the source.
internal sealed class CoreKernelInterpreter
{
    // Backtrack-stack ids, identical to the emitted kernels'.
    private const int Back = 1 << 20;
    private const int Look = 2 << 20;
    private const int Limit = 3 << 20;
    private const int Call = 4 << 20;

    private enum Op : byte
    {
        Unreachable, Nop, Match,
        LiteralF, LiteralB, AnyF, AnyB, ClassF, ClassB, LiteralRun,
        RunAll, RunAnyNoNewline, RunAccept, RunReject, RunLoop, RunTail,
        SplitPlain, SplitStart,
        CapStart0, CapEnd0, CapStart, CapEnd, CapStartOpen, CapEndOpen, Clear,
        AssertStart, AssertSearchStart, AssertEnd, LineStartXPath, LineEndXPath, LineEndFinalLf, LineStart, LineEnd,
        WordBoundary, NotWordBoundary, StepBack, BehindScan, LookStart, LookEndNegative, LookEndPositive, CallOp, CallReturn,
    }

    // Instruction flags.
    private const int SurrogateSensitive = 1;
    private const int AtomicRun = 2;
    private const int FollowExcept = 4;
    private const int LeadingRun = 8;
    private const int ClassNonAsciiTrue = 16; // class membership of every unit >= 128 when not slow
    private const int ClassNonAsciiSlow = 32; // units >= 128 need the full class test
    private const int HasNextStart = 64;
    private const int NextNonAscii = 128;
    private const int NextEnd = 256;
    private const int HasAltStart = 512;
    private const int AltNonAscii = 1024;
    private const int AltEnd = 2048;
    private const int LookLimited = 4096;
    private const int LookAtomic = 8192;
    private const int LineLfOnly = 16384;
    private const int RejectNewline = 32768;
    private const int LookNegative = 65536;

    [StructLayout(LayoutKind.Sequential)]
    private struct Instr
    {
        internal Op Op;
        internal char Ch;
        internal int Flags;
        internal int Next;
        internal int Alt;
        internal int Operand;
        internal int Count;
        internal ulong Lo, Hi;   // class ASCII membership, or the Next branch's first ASCII units
        internal ulong Lo2, Hi2; // the Alternate branch's first ASCII units
    }

    private readonly Instr[] _code;
    private readonly int _entry;
    // Per node (by plan index), only where an instruction needs them.
    private readonly CharacterClass?[] _classes;
    private readonly SearchValues<char>?[] _runValues;
    private readonly SearchValues<char>?[] _follow;
    private readonly string?[] _texts;
    private readonly int[]?[] _saves;   // Call/CallReturn: -1 = group zero's start (caps[0]), k >= 0 = open-start register k
    private readonly int[]?[] _sites;   // CallReturn: its call sites
    private static readonly SearchValues<char> Newline = SearchValues.Create("\n");

    private readonly bool _track;
    private readonly int _slots;
    private readonly int _openCount;
    private readonly int _cfpSlot;
    private readonly bool _hasCalls;
    private readonly bool _hasLimitFrames;
    private readonly bool _unicodeScalars;
    private readonly bool _sticky;
    private readonly bool _anchored;
    private readonly bool _surrogateScan;
    private readonly int _minLength;
    private readonly string? _requiredLiteral;
    private readonly bool _requiredLiteralInMatch;
    private readonly int _requiredLiteralMinOffset;
    private readonly SearchValues<char>? _requiredSet;
    private readonly string? _literalPrefix;
    private readonly SearchValues<char>? _firstSet;
    private readonly bool _firstSetExcept;

    internal CoreKernelInterpreter(CoreKernelPlan plan, bool trackCaptures)
    {
        var nodes = plan.Nodes;
        _track = trackCaptures;
        _slots = trackCaptures ? 2 * plan.GroupCount : 2;
        _cfpSlot = 2 * plan.GroupCount;
        _hasCalls = plan.HasCalls;
        _hasLimitFrames = plan.HasLimitFrames;
        _unicodeScalars = plan.UnicodeScalars;
        _sticky = plan.Sticky;
        _anchored = plan.Anchored;
        _surrogateScan = plan.SurrogateScan;
        _minLength = plan.MinLength;
        _requiredLiteral = plan.RequiredLiteral;
        _requiredLiteralInMatch = plan.RequiredLiteralInMatch;
        _requiredLiteralMinOffset = plan.RequiredLiteralMinOffset;
        _requiredSet = plan.RequiredSet is { Length: > 0 } rs ? SearchValues.Create(rs) : null;
        _literalPrefix = plan.LiteralPrefix;
        _firstSet = plan.LiteralPrefix is null && plan.FirstSet is { Length: > 0 } fs ? SearchValues.Create(fs) : null;
        _firstSetExcept = plan.FirstSetExcept;

        var openIndex = new Dictionary<int, int>();
        if (trackCaptures)
        {
            foreach (var g in plan.OpenGroups)
            {
                openIndex[g] = openIndex.Count;
            }
        }

        _openCount = openIndex.Count;
        _code = new Instr[Math.Max(1, nodes.Length)];
        _classes = new CharacterClass?[nodes.Length];
        _runValues = new SearchValues<char>?[nodes.Length];
        _follow = new SearchValues<char>?[nodes.Length];
        _texts = new string?[nodes.Length];
        _saves = new int[]?[nodes.Length];
        _sites = new int[]?[nodes.Length];
        _entry = -1;
        for (var i = 0; i < nodes.Length; i++)
        {
            if (!plan.Reachable[i])
            {
                continue;
            }

            if (_entry < 0)
            {
                _entry = i;
            }

            _code[i] = Decode(plan, i, openIndex);
        }

        if (_entry < 0)
        {
            _entry = 0;
        }
    }

    // A CoreKernel delegate over this interpreter: the same shape the executors take from the source generator.
    internal CoreKernel AsKernel() => Run;

    internal CoreMatchAtKernel AsMatchAtKernel() => MatchAt;

    private Instr Decode(CoreKernelPlan plan, int i, Dictionary<int, int> openIndex)
    {
        ref readonly var n = ref plan.Nodes[i];
        var ins = new Instr { Next = n.Next, Alt = n.Alternate, Operand = n.Operand, Count = n.Count };
        if (n.SurrogateSensitive)
        {
            ins.Flags |= SurrogateSensitive;
        }

        switch (n.Op)
        {
            case KernelOp.Literal:
                ins.Op = n.Backward ? Op.LiteralB : Op.LiteralF;
                ins.Ch = (char)n.Operand;
                break;
            case KernelOp.Any:
                ins.Op = n.Backward ? Op.AnyB : Op.AnyF;
                if (!plan.DotAll)
                {
                    ins.Flags |= RejectNewline;
                }

                break;
            case KernelOp.Class:
                ins.Op = n.Backward ? Op.ClassB : Op.ClassF;
                SetClass(ref ins, i, n.Class!);
                break;
            case KernelOp.LiteralRun:
                ins.Op = Op.LiteralRun;
                _texts[i] = n.Text!;
                break;
            case KernelOp.ClassRun:
                if (n.Operand == 1)
                {
                    ins.Op = plan.DotAll ? Op.RunAll : Op.RunAnyNoNewline;
                }
                else
                {
                    var sv = n.Class!.CreateCharSearchValues(out var negated);
                    if (sv is not null)
                    {
                        ins.Op = negated ? Op.RunReject : Op.RunAccept;
                        _runValues[i] = sv;
                    }
                    else
                    {
                        ins.Op = Op.RunLoop;
                        SetClass(ref ins, i, n.Class!);
                    }
                }

                if (n.Atomic)
                {
                    ins.Flags |= AtomicRun;
                }
                else if (n.Follow is { } follow)
                {
                    _follow[i] = SearchValues.Create(follow);
                    if (n.FollowExcept)
                    {
                        ins.Flags |= FollowExcept;
                    }
                }

                if (i == plan.LeadingRunNode)
                {
                    ins.Flags |= LeadingRun;
                }

                break;
            case KernelOp.Split:
                if (n.NextStart is null && n.AlternateStart is null)
                {
                    ins.Op = Op.SplitPlain;
                    break;
                }

                ins.Op = Op.SplitStart;
                if (n.NextStart is { } ns)
                {
                    ins.Flags |= HasNextStart | (ns.NonAscii ? NextNonAscii : 0) | (ns.End ? NextEnd : 0);
                    ins.Lo = ns.Low;
                    ins.Hi = ns.High;
                }

                if (n.AlternateStart is { } a)
                {
                    ins.Flags |= HasAltStart | (a.NonAscii ? AltNonAscii : 0) | (a.End ? AltEnd : 0);
                    ins.Lo2 = a.Low;
                    ins.Hi2 = a.High;
                }

                break;
            case KernelOp.CaptureStart:
                if (n.Operand == 0)
                {
                    ins.Op = Op.CapStart0;
                }
                else if (openIndex.TryGetValue(n.Operand, out var startReg))
                {
                    ins.Op = Op.CapStartOpen;
                    ins.Count = startReg;
                }
                else
                {
                    ins.Op = _track ? Op.CapStart : Op.Nop;
                }

                break;
            case KernelOp.CaptureEnd:
                if (n.Operand == 0)
                {
                    ins.Op = Op.CapEnd0;
                }
                else if (openIndex.TryGetValue(n.Operand, out var endReg))
                {
                    ins.Op = Op.CapEndOpen;
                    ins.Count = endReg;
                }
                else
                {
                    ins.Op = _track ? Op.CapEnd : Op.Nop;
                }

                break;
            case KernelOp.Clear:
                ins.Op = _track ? Op.Clear : Op.Nop;
                break;
            case KernelOp.AssertStart:
                ins.Op = Op.AssertStart;
                break;
            case KernelOp.AssertSearchStart:
                ins.Op = Op.AssertSearchStart;
                break;
            case KernelOp.AssertEnd:
                ins.Op = Op.AssertEnd;
                break;
            case KernelOp.AssertLineStart:
                ins.Op = n.Operand == 2 ? Op.LineStartXPath : Op.LineStart;
                if (n.Operand == 1)
                {
                    ins.Flags |= LineLfOnly;
                }

                break;
            case KernelOp.AssertLineEnd:
                ins.Op = n.Operand == 2 ? Op.LineEndXPath : n.Operand == 3 ? Op.LineEndFinalLf : Op.LineEnd;
                if (n.Operand == 1)
                {
                    ins.Flags |= LineLfOnly;
                }

                break;
            case KernelOp.WordBoundary:
            case KernelOp.NotWordBoundary:
                ins.Op = n.Op == KernelOp.WordBoundary ? Op.WordBoundary : Op.NotWordBoundary;
                SetClass(ref ins, i, n.Class!);
                break;
            case KernelOp.StepBack:
                ins.Op = Op.StepBack;
                break;
            case KernelOp.BehindScan:
                ins.Op = Op.BehindScan;
                break;
            case KernelOp.LookStart:
                ins.Op = Op.LookStart;
                // Count carries the frame id: a limit or look frame base plus the node.
                ins.Count = ((n.Operand & LookFlags.Limit) != 0 ? Limit : Look) + i;
                if ((n.Operand & LookFlags.Limit) != 0)
                {
                    ins.Flags |= LookLimited;
                }

                if ((n.Operand & LookFlags.Negative) != 0)
                {
                    ins.Flags |= LookNegative;
                }

                break;
            case KernelOp.LookEnd:
                {
                    var flags = plan.Nodes[n.Operand].Operand;
                    ins.Op = (flags & LookFlags.Negative) != 0 ? Op.LookEndNegative : Op.LookEndPositive;
                    ins.Flags |= ((flags & LookFlags.Limit) != 0 ? LookLimited : 0) | ((flags & LookFlags.Atomic) != 0 ? LookAtomic : 0);
                    break;
                }
            case KernelOp.Call:
                ins.Op = Op.CallOp;
                _saves[i] = Saves(n, openIndex);
                break;
            case KernelOp.CallReturn:
                if (n.Targets is not { Length: > 0 } targets)
                {
                    ins.Op = Op.Nop;
                    break;
                }

                ins.Op = Op.CallReturn;
                _saves[i] = Saves(n, openIndex);
                _sites[i] = targets;
                break;
            case KernelOp.Jump:
                // A Jump does nothing: control continues at Next.
                ins.Op = Op.Nop;
                break;
            case KernelOp.Match:
                ins.Op = Op.Match;
                break;
            default:
                throw new NotSupportedException("The kernel interpreter does not model " + n.Op + ".");
        }

        return ins;
    }

    private int[] Saves(in KernelNode n, Dictionary<int, int> openIndex)
        => (n.Groups ?? []).Where(g => _track || g == 0).Select(g => g == 0 ? -1 : openIndex[g]).ToArray();

    // The ASCII membership as bitmaps, and the units >= 128 as a constant or the full test.
    private void SetClass(ref Instr ins, int i, CharacterClass cls)
    {
        for (var ch = 0; ch < 128; ch++)
        {
            if (TestClass(cls, ch))
            {
                if (ch < 64)
                {
                    ins.Lo |= 1UL << ch;
                }
                else
                {
                    ins.Hi |= 1UL << (ch - 64);
                }
            }
        }

        var ranges = cls.Ranges;
        var allAscii = true;
        foreach (var r in ranges)
        {
            if (r.Last >= 128)
            {
                allAscii = false;
            }
        }

        if (allAscii)
        {
            ins.Flags |= cls.Negated ? ClassNonAsciiTrue : 0;
        }
        else
        {
            ins.Flags |= ClassNonAsciiSlow;
            _classes[i] = cls;
        }
    }

    // The emitted kernels' class test: inline range compares up to MaxClassRangesInline ranges, otherwise MatchesBmpChar.
    private static bool TestClass(CharacterClass cls, int ch)
    {
        var ranges = cls.Ranges;
        if (ranges.Length == 0)
        {
            return cls.Negated;
        }

        if (ranges.Length <= CoreKernelPlan.MaxClassRangesInline)
        {
            var hit = false;
            foreach (var r in ranges)
            {
                if (r.First == r.Last ? ch == r.First : (uint)(ch - r.First) <= (uint)(r.Last - r.First))
                {
                    hit = true;
                    break;
                }
            }

            return cls.Negated ? !hit : hit;
        }

        return cls.MatchesBmpChar((char)ch);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool InClass(ref Instr o, int pc, int ch)
    {
        if (ch < 128)
        {
            return (((ch < 64 ? o.Lo : o.Hi) >> (ch & 63)) & 1) != 0;
        }

        return (o.Flags & ClassNonAsciiSlow) != 0 ? TestClass(_classes[pc]!, ch) : (o.Flags & ClassNonAsciiTrue) != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanStart(ulong lo, ulong hi, bool nonAscii, bool atEnd, int ch)
        => ch < 0 ? atEnd : ch < 128 ? (((ch < 64 ? lo : hi) >> (ch & 63)) & 1) != 0 : nonAscii;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSurrogate(int unit) => (uint)(unit - 0xD800) <= 0x7FFu;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsLineTerminator(int ch, bool lfOnly)
        => lfOnly ? ch == '\n' : ch == '\n' || ch == '\r' || (uint)(ch - 0x2028) <= 1u;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryPush(ref int st, ref int sp, int stackLen, int id, int b, int c)
    {
        if (sp + 3 > stackLen)
        {
            return false;
        }

        Unsafe.Add(ref st, sp) = id;
        Unsafe.Add(ref st, sp + 1) = b;
        Unsafe.Add(ref st, sp + 2) = c;
        sp += 3;
        return true;
    }

    internal int Run(ReadOnlySpan<char> input, int startAt, Span<int> caps, Span<int> stack, long maxSteps, ref long work, ref KernelGuard guard)
        => Execute(input, startAt, startAt, singleStart: false, caps, stack, maxSteps, ref work, ref guard, out _);

    internal int MatchAt(ReadOnlySpan<char> input, int pos, int searchStart, Span<int> caps, Span<int> stack, long maxSteps, ref long work, ref KernelGuard guard, out int leadingEnd)
        => Execute(input, pos, searchStart, singleStart: true, caps, stack, maxSteps, ref work, ref guard, out leadingEnd);

    private int Execute(ReadOnlySpan<char> input, int startAt, int searchStart, bool singleStart, Span<int> caps, Span<int> stack, long maxSteps, ref long work, ref KernelGuard guard, out int leadingEnd)
    {
        leadingEnd = -1;
        ref var code = ref _code[0];
        ref var inp = ref MemoryMarshal.GetReference(input);
        ref var st = ref MemoryMarshal.GetReference(stack);
        ref var cp = ref MemoryMarshal.GetReference(caps);
        var len = input.Length;
        var stackLen = stack.Length - _openCount;
        var cfpSlot = _cfpSlot;
        long w = 0;
        var poll = guard.NextPoll;
        int pr;
        var start = startAt;
        var lastStart = len - _minLength;
        int p = 0, sp = 0, fp = -1, cfp = -1, lim = len, resume = 0, b = 0, c = 0, end = 0, pc = 0, id = 0, r = 0, d = 0, ci = 0;

        if (singleStart)
        {
            if (start > lastStart || (_anchored && start > 0))
            {
                goto noMatch;
            }

            goto attempt;
        }

        if (_requiredLiteral is { } required)
        {
            if (_requiredLiteralInMatch)
            {
                c = CoreKernelHelpers.LastIndexOfLiteral(input, startAt, required);
                if (c < 0)
                {
                    goto noMatch;
                }

                if (c < lastStart)
                {
                    lastStart = c;
                }
            }
            else if (startAt + _requiredLiteralMinOffset > len
                || CoreKernelHelpers.IndexOfPrefix(input, startAt + _requiredLiteralMinOffset, required) < 0)
            {
                goto noMatch;
            }
        }

        if (_requiredSet is { } requiredSet)
        {
            c = CoreKernelHelpers.LastIndexOfAny(input, startAt, requiredSet);
            if (c < 0)
            {
                goto noMatch;
            }

            if (c < lastStart)
            {
                lastStart = c;
            }
        }

        if (_surrogateScan && CoreKernelHelpers.HasAnySurrogate(input))
        {
            goto surrogate;
        }

    nextStart:
        if (start > lastStart)
        {
            goto noMatch;
        }

        if (w > maxSteps)
        {
            goto budget;
        }

        if (w >= poll)
        {
            pr = guard.Poll(w);
            if (pr != 0)
            {
                work = w;
                return pr;
            }

            poll = guard.NextPoll;
        }

        if (_anchored && start > 0)
        {
            goto noMatch;
        }

        if (_literalPrefix is { } prefix)
        {
            c = CoreKernelHelpers.IndexOfPrefix(input, start, prefix);
            if (c < 0)
            {
                goto noMatch;
            }

            start = c;
        }
        else if (_firstSet is { } firstSet)
        {
            c = _firstSetExcept ? CoreKernelHelpers.IndexOfAnyExcept(input, start, firstSet) : CoreKernelHelpers.IndexOfAny(input, start, firstSet);
            if (c < 0)
            {
                goto noMatch;
            }

            start = c;
            if (_firstSetExcept && _unicodeScalars && start < len && IsSurrogate(Unsafe.Add(ref inp, start)))
            {
                goto surrogate;
            }
        }
        else if (_unicodeScalars && start < len && IsSurrogate(Unsafe.Add(ref inp, start)))
        {
            goto surrogate;
        }

    attempt:
        w++;
        resume = 0;
        if (_slots == 2)
        {
            cp = -1;
            Unsafe.Add(ref cp, 1) = -1;
        }
        else
        {
            caps.Slice(0, _slots).Fill(-1);
        }

        sp = 0;
        fp = -1;
        cfp = -1;
        lim = len;
        p = start;
        pc = _entry;

    dispatch:
        while (true)
        {
            ref var o = ref Unsafe.Add(ref code, pc);
            switch (o.Op)
            {
                case Op.Nop:
                    pc = o.Next;
                    continue;
                case Op.LiteralF:
                    if (p >= lim || Unsafe.Add(ref inp, p) != o.Ch)
                    {
                        goto fail;
                    }

                    p++;
                    w++;
                    pc = o.Next;
                    continue;
                case Op.LiteralB:
                    if (p <= 0 || Unsafe.Add(ref inp, p - 1) != o.Ch)
                    {
                        goto fail;
                    }

                    p--;
                    w++;
                    pc = o.Next;
                    continue;
                case Op.AnyF:
                    if (p >= lim)
                    {
                        goto fail;
                    }

                    ci = Unsafe.Add(ref inp, p);
                    if ((o.Flags & SurrogateSensitive) != 0 && IsSurrogate(ci))
                    {
                        goto surrogate;
                    }

                    if ((o.Flags & RejectNewline) != 0 && ci == '\n')
                    {
                        goto fail;
                    }

                    p++;
                    w++;
                    pc = o.Next;
                    continue;
                case Op.AnyB:
                    if (p <= 0)
                    {
                        goto fail;
                    }

                    ci = Unsafe.Add(ref inp, p - 1);
                    if ((o.Flags & SurrogateSensitive) != 0 && IsSurrogate(ci))
                    {
                        goto surrogate;
                    }

                    if ((o.Flags & RejectNewline) != 0 && ci == '\n')
                    {
                        goto fail;
                    }

                    p--;
                    w++;
                    pc = o.Next;
                    continue;
                case Op.ClassF:
                    if (p >= lim)
                    {
                        goto fail;
                    }

                    ci = Unsafe.Add(ref inp, p);
                    if ((o.Flags & SurrogateSensitive) != 0 && IsSurrogate(ci))
                    {
                        goto surrogate;
                    }

                    if (!InClass(ref o, pc, ci))
                    {
                        goto fail;
                    }

                    p++;
                    w++;
                    pc = o.Next;
                    continue;
                case Op.ClassB:
                    if (p <= 0)
                    {
                        goto fail;
                    }

                    ci = Unsafe.Add(ref inp, p - 1);
                    if ((o.Flags & SurrogateSensitive) != 0 && IsSurrogate(ci))
                    {
                        goto surrogate;
                    }

                    if (!InClass(ref o, pc, ci))
                    {
                        goto fail;
                    }

                    p--;
                    w++;
                    pc = o.Next;
                    continue;
                case Op.LiteralRun:
                    {
                        var text = _texts[pc]!;
                        var tl = text.Length;
                        if (lim - p < tl)
                        {
                            goto fail;
                        }

                        if (tl <= CoreKernelPlan.MaxLiteralRunInline)
                        {
                            for (var j = 0; j < tl; j++)
                            {
                                if (Unsafe.Add(ref inp, p + j) != text[j])
                                {
                                    goto fail;
                                }
                            }
                        }
                        else if (!input.Slice(p, tl).SequenceEqual(text.AsSpan()))
                        {
                            goto fail;
                        }

                        p += tl;
                        w += tl;
                        pc = o.Next;
                        continue;
                    }
                case Op.RunAll:
                    end = lim;
                    goto case Op.RunTail;
                case Op.RunAnyNoNewline:
                    end = CoreKernelHelpers.RunEndNegated(input, p, lim, Newline);
                    goto case Op.RunTail;
                case Op.RunAccept:
                    end = CoreKernelHelpers.RunEnd(input, p, lim, _runValues[pc]!);
                    goto case Op.RunTail;
                case Op.RunReject:
                    end = CoreKernelHelpers.RunEndNegated(input, p, lim, _runValues[pc]!);
                    goto case Op.RunTail;
                case Op.RunLoop:
                    end = p;
                    while (end < lim && InClass(ref o, pc, Unsafe.Add(ref inp, end)))
                    {
                        end++;
                    }

                    goto case Op.RunTail;
                case Op.RunTail:
                    // Shared by the run kinds above: end is the run's end.
                    if ((o.Flags & SurrogateSensitive) != 0 && CoreKernelHelpers.HasSurrogate(input, p, end))
                    {
                        goto surrogate;
                    }

                    if ((o.Flags & LeadingRun) != 0 && resume == 0)
                    {
                        resume = end + 1;
                    }

                    c = p + o.Count;
                    if (end < c)
                    {
                        goto fail;
                    }

                    w += end - p;
                    if ((o.Flags & AtomicRun) == 0)
                    {
                        b = BackOff(ref o, pc, input, c, end);
                        if (b >= 0 && !TryPush(ref st, ref sp, stackLen, Back + pc, b, c))
                        {
                            goto overflow;
                        }
                    }

                    p = end;
                    pc = o.Next;
                    continue;
                case Op.SplitPlain:
                    if (!TryPush(ref st, ref sp, stackLen, o.Alt, p, 0))
                    {
                        goto overflow;
                    }

                    pc = o.Next;
                    continue;
                case Op.SplitStart:
                    ci = p < lim ? Unsafe.Add(ref inp, p) : -1;
                    if ((o.Flags & HasNextStart) != 0 && !CanStart(o.Lo, o.Hi, (o.Flags & NextNonAscii) != 0, (o.Flags & NextEnd) != 0, ci))
                    {
                        pc = o.Alt;
                        continue;
                    }

                    if (((o.Flags & HasAltStart) == 0 || CanStart(o.Lo2, o.Hi2, (o.Flags & AltNonAscii) != 0, (o.Flags & AltEnd) != 0, ci))
                        && !TryPush(ref st, ref sp, stackLen, o.Alt, p, 0))
                    {
                        goto overflow;
                    }

                    pc = o.Next;
                    continue;
                case Op.CapStart0:
                    cp = p;
                    pc = o.Next;
                    continue;
                case Op.CapEnd0:
                    Unsafe.Add(ref cp, 1) = p;
                    pc = o.Next;
                    continue;
                case Op.CapStart:
                    {
                        var slot = 2 * o.Operand;
                        if (sp != 0 && !TryPush(ref st, ref sp, stackLen, -1 - slot, Unsafe.Add(ref cp, slot), 0))
                        {
                            goto overflow;
                        }

                        Unsafe.Add(ref cp, slot) = p;
                        pc = o.Next;
                        continue;
                    }
                case Op.CapEnd:
                    {
                        var slot = 2 * o.Operand + 1;
                        if (sp != 0 && !TryPush(ref st, ref sp, stackLen, -1 - slot, Unsafe.Add(ref cp, slot), 0))
                        {
                            goto overflow;
                        }

                        Unsafe.Add(ref cp, slot) = p;
                        pc = o.Next;
                        continue;
                    }
                case Op.CapStartOpen:
                    {
                        var k = o.Count;
                        if (sp != 0 && !TryPush(ref st, ref sp, stackLen, -1 - (cfpSlot + 1 + k), Unsafe.Add(ref st, stackLen + k), 0))
                        {
                            goto overflow;
                        }

                        Unsafe.Add(ref st, stackLen + k) = p;
                        pc = o.Next;
                        continue;
                    }
                case Op.CapEndOpen:
                    {
                        var slot = 2 * o.Operand;
                        if (sp != 0 && !TryPush(ref st, ref sp, stackLen, -1 - slot, Unsafe.Add(ref cp, slot), 0))
                        {
                            goto overflow;
                        }

                        Unsafe.Add(ref cp, slot) = Unsafe.Add(ref st, stackLen + o.Count);
                        if (sp != 0 && !TryPush(ref st, ref sp, stackLen, -1 - (slot + 1), Unsafe.Add(ref cp, slot + 1), 0))
                        {
                            goto overflow;
                        }

                        Unsafe.Add(ref cp, slot + 1) = p;
                        pc = o.Next;
                        continue;
                    }
                case Op.Clear:
                    for (var g = o.Operand; g < o.Operand + o.Count; g++)
                    {
                        for (var slot = 2 * g; slot <= 2 * g + 1; slot++)
                        {
                            if (Unsafe.Add(ref cp, slot) != -1)
                            {
                                if (sp != 0 && !TryPush(ref st, ref sp, stackLen, -1 - slot, Unsafe.Add(ref cp, slot), 0))
                                {
                                    goto overflow;
                                }

                                Unsafe.Add(ref cp, slot) = -1;
                            }
                        }
                    }

                    pc = o.Next;
                    continue;
                case Op.AssertStart:
                    if (p != 0)
                    {
                        goto fail;
                    }

                    pc = o.Next;
                    continue;
                case Op.AssertSearchStart:
                    if (p != searchStart)
                    {
                        goto fail;
                    }

                    pc = o.Next;
                    continue;
                case Op.AssertEnd:
                    if (p != len)
                    {
                        goto fail;
                    }

                    pc = o.Next;
                    continue;
                case Op.LineStartXPath:
                    // XPath: a line starts at 0, or after an LF that is not the final unit.
                    if (p != 0 && (p >= len || Unsafe.Add(ref inp, p - 1) != '\n'))
                    {
                        goto fail;
                    }

                    pc = o.Next;
                    continue;
                case Op.LineEndXPath:
                    // XPath: a line ends before an LF, or at the end unless the input ends with an LF (and is non-empty).
                    if (p < len ? Unsafe.Add(ref inp, p) != '\n' : p != 0 && Unsafe.Add(ref inp, p - 1) == '\n')
                    {
                        goto fail;
                    }

                    pc = o.Next;
                    continue;
                case Op.LineEndFinalLf:
                    // PCRE2 non-multiline $ and \Z: the end, or before a final LF.
                    if (p != len && (p + 1 != len || Unsafe.Add(ref inp, p) != '\n'))
                    {
                        goto fail;
                    }

                    pc = o.Next;
                    continue;
                case Op.LineStart:
                    if (p != 0 && !IsLineTerminator(Unsafe.Add(ref inp, p - 1), (o.Flags & LineLfOnly) != 0))
                    {
                        goto fail;
                    }

                    pc = o.Next;
                    continue;
                case Op.LineEnd:
                    if (p != len && !IsLineTerminator(Unsafe.Add(ref inp, p), (o.Flags & LineLfOnly) != 0))
                    {
                        goto fail;
                    }

                    pc = o.Next;
                    continue;
                case Op.WordBoundary:
                case Op.NotWordBoundary:
                    {
                        var left = p > 0 && InClass(ref o, pc, Unsafe.Add(ref inp, p - 1));
                        var right = p < len && InClass(ref o, pc, Unsafe.Add(ref inp, p));
                        if ((left != right) != (o.Op == Op.WordBoundary))
                        {
                            goto fail;
                        }

                        pc = o.Next;
                        continue;
                    }
                case Op.StepBack:
                    if (p < o.Count)
                    {
                        goto fail;
                    }

                    p -= o.Count;
                    w++;
                    pc = o.Next;
                    continue;
                case Op.BehindScan:
                    // Candidate starts from Count back to Operand back (-1: to the input's start), nearest first.
                    end = p - o.Count;
                    if (end < 0)
                    {
                        goto fail;
                    }

                    c = o.Operand < 0 ? 0 : p - o.Operand < 0 ? 0 : p - o.Operand;
                    if (end > c && !TryPush(ref st, ref sp, stackLen, Back + pc, end - 1, c))
                    {
                        goto overflow;
                    }

                    p = end;
                    w++;
                    pc = o.Next;
                    continue;
                case Op.LookStart:
                    if (!TryPush(ref st, ref sp, stackLen, o.Count, p, fp))
                    {
                        goto overflow;
                    }

                    fp = sp - 3;
                    if ((o.Flags & LookLimited) != 0)
                    {
                        lim = p;
                    }

                    pc = o.Next;
                    continue;
                case Op.LookEndNegative:
                    // The body of a negative assertion matched (a limited body only when it ended at the saved position):
                    // undo its captures, drop its choices, then fail.
                    if ((o.Flags & LookLimited) != 0 && p != Unsafe.Add(ref st, fp + 1))
                    {
                        goto fail;
                    }

                    w += (sp - fp) / 3;
                    for (r = sp - 3; r > fp; r -= 3)
                    {
                        id = Unsafe.Add(ref st, r);
                        if (id < 0)
                        {
                            Restore(ref cp, ref st, stackLen, ref cfp, -1 - id, Unsafe.Add(ref st, r + 1));
                        }
                    }

                    sp = fp;
                    fp = Unsafe.Add(ref st, sp + 2);
                    lim = RestoreLim(ref st, fp, len, lim);
                    goto fail;
                case Op.LookEndPositive:
                    // The body of a positive assertion matched: drop its choices and the frame but keep the capture undo
                    // entries (compacted in order), and resume at the saved position (an atomic group keeps the end).
                    if ((o.Flags & LookLimited) != 0 && p != Unsafe.Add(ref st, fp + 1))
                    {
                        goto fail;
                    }

                    w += (sp - fp) / 3;
                    end = Unsafe.Add(ref st, fp + 1);
                    c = Unsafe.Add(ref st, fp + 2);
                    d = fp;
                    for (r = fp + 3; r < sp; r += 3)
                    {
                        id = Unsafe.Add(ref st, r);
                        if (id < 0)
                        {
                            Unsafe.Add(ref st, d) = id;
                            Unsafe.Add(ref st, d + 1) = Unsafe.Add(ref st, r + 1);
                            Unsafe.Add(ref st, d + 2) = Unsafe.Add(ref st, r + 2);
                            d += 3;
                        }
                    }

                    sp = d;
                    fp = c;
                    lim = RestoreLim(ref st, fp, len, lim);
                    if ((o.Flags & LookAtomic) == 0)
                    {
                        p = end;
                    }

                    pc = o.Next;
                    continue;
                case Op.CallOp:
                    {
                        // The frame: the site (the return address), the caller's frame and the group with the callee's
                        // depth; below it the saved open starts. A call at the interpreter's nest limit fails.
                        d = cfp < 0 ? 0 : Unsafe.Add(ref st, cfp + 2) & 31;
                        if (d >= 19)
                        {
                            goto fail;
                        }

                        w++;
                        if (w > maxSteps)
                        {
                            goto budget;
                        }

                        if (sp != 0 && !TryPush(ref st, ref sp, stackLen, -1 - cfpSlot, cfp, 0))
                        {
                            goto overflow;
                        }

                        foreach (var k in _saves[pc]!)
                        {
                            var pushed = k < 0
                                ? TryPush(ref st, ref sp, stackLen, -1, cp, 0)
                                : TryPush(ref st, ref sp, stackLen, -1 - (cfpSlot + 1 + k), Unsafe.Add(ref st, stackLen + k), 0);
                            if (!pushed)
                            {
                                goto overflow;
                            }
                        }

                        if (!TryPush(ref st, ref sp, stackLen, Call + pc, cfp, (o.Operand << 5) | (d + 1)))
                        {
                            goto overflow;
                        }

                        cfp = sp - 3;
                        pc = o.Alt;
                        continue;
                    }
                case Op.CallReturn:
                    {
                        if (cfp < 0 || Unsafe.Add(ref st, cfp + 2) >> 5 != o.Operand)
                        {
                            pc = o.Next;
                            continue;
                        }

                        var saves = _saves[pc]!;
                        for (var j = 0; j < saves.Length; j++)
                        {
                            var saved = Unsafe.Add(ref st, cfp - (3 * (saves.Length - j) - 1));
                            var k = saves[j];
                            if (k < 0)
                            {
                                // The match start, which only the whole pattern's calls save: no choice point reads it.
                                cp = saved;
                            }
                            else
                            {
                                if (sp != 0 && !TryPush(ref st, ref sp, stackLen, -1 - (cfpSlot + 1 + k), Unsafe.Add(ref st, stackLen + k), 0))
                                {
                                    goto overflow;
                                }

                                Unsafe.Add(ref st, stackLen + k) = saved;
                            }
                        }

                        if (!TryPush(ref st, ref sp, stackLen, -1 - cfpSlot, cfp, 0))
                        {
                            goto overflow;
                        }

                        var sites = _sites[pc]!;
                        if (sites.Length == 1)
                        {
                            cfp = Unsafe.Add(ref st, cfp + 1);
                            pc = Unsafe.Add(ref code, sites[0]).Next;
                            continue;
                        }

                        id = Unsafe.Add(ref st, cfp) - Call;
                        cfp = Unsafe.Add(ref st, cfp + 1);
                        if (Array.IndexOf(sites, id) < 0)
                        {
                            goto fail;
                        }

                        pc = Unsafe.Add(ref code, id).Next;
                        continue;
                    }
                case Op.Match:
                    work = w;
                    return CoreKernelResult.Match;
                default:
                    throw new InvalidOperationException("Unreachable kernel instruction.");
            }
        }

    fail:
        if (sp == 0)
        {
            goto advance;
        }

        w++;
        if (w > maxSteps)
        {
            goto budget;
        }

        if (w >= poll)
        {
            pr = guard.Poll(w);
            if (pr != 0)
            {
                work = w;
                return pr;
            }

            poll = guard.NextPoll;
        }

        sp -= 3;
        id = Unsafe.Add(ref st, sp);
        b = Unsafe.Add(ref st, sp + 1);
        c = Unsafe.Add(ref st, sp + 2);
        if (id < 0)
        {
            Restore(ref cp, ref st, stackLen, ref cfp, -1 - id, b);
            goto fail;
        }

        if (_hasCalls && id >= Call)
        {
            // A call frame: the callee ran out of choices, so the call fails; its caller's frame is current again.
            cfp = b;
            goto fail;
        }

        p = b;
        if (id < Back)
        {
            // A Split alternative.
            pc = id;
            goto dispatch;
        }

        if (id < Look)
        {
            pc = id - Back;
            ref var o = ref Unsafe.Add(ref code, pc);
            if (o.Op == Op.BehindScan)
            {
                // The next candidate start, one unit nearer the input's start, down to c.
                if (p > c && !TryPush(ref st, ref sp, stackLen, id, p - 1, c))
                {
                    goto overflow;
                }
            }
            else
            {
                // A class run gives back: resume the continuation at the popped position and arm the next back-off.
                b = BackOff(ref o, pc, input, c, p);
                if (b >= 0 && !TryPush(ref st, ref sp, stackLen, id, b, c))
                {
                    goto overflow;
                }
            }

            pc = o.Next;
            goto dispatch;
        }

        if (id < Call)
        {
            // A look-around's body ran out of alternatives (its capture changes are already undone): a positive
            // assertion fails, a negative one holds and continues at the saved position.
            pc = id - (id >= Limit ? Limit : Look);
            fp = c;
            lim = RestoreLim(ref st, fp, len, lim);
            if ((Unsafe.Add(ref code, pc).Flags & LookNegative) == 0)
            {
                goto fail;
            }

            pc = Unsafe.Add(ref code, pc).Alt;
            goto dispatch;
        }

    advance:
        if (singleStart)
        {
            leadingEnd = resume > 0 ? resume - 1 : -1;
            goto noMatch;
        }

        if (_sticky)
        {
            goto noMatch;
        }

        start++;
        if (resume > start)
        {
            start = resume;
        }

        goto nextStart;

    overflow:
        work = w;
        return CoreKernelResult.StackExhausted;
    surrogate:
        work = w;
        return CoreKernelResult.SurrogateEncountered;
    budget:
        work = w;
        return CoreKernelResult.StepBudgetExceeded;
    noMatch:
        work = w;
        return CoreKernelResult.NoMatch;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int BackOff(ref Instr o, int pc, ReadOnlySpan<char> input, int c, int to)
    {
        // The next back-off position of a non-atomic class run below to, or -1: the previous unit, or the last unit in
        // [c, to) the continuation can start with when that set is known.
        var follow = _follow[pc];
        if (follow is null)
        {
            return to > c ? to - 1 : -1;
        }

        return (o.Flags & FollowExcept) != 0
            ? CoreKernelHelpers.LastInRangeExcept(input, c, to, follow)
            : CoreKernelHelpers.LastInRange(input, c, to, follow);
    }

    // After a frame is left, the consumption limit is the nearest enclosing limit frame's saved position.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int RestoreLim(ref int st, int fp, int len, int lim)
    {
        if (!_hasLimitFrames)
        {
            return lim;
        }

        for (var r = fp; ; r = Unsafe.Add(ref st, r + 2))
        {
            if (r < 0)
            {
                return len;
            }

            if (Unsafe.Add(ref st, r) >= Limit)
            {
                return Unsafe.Add(ref st, r + 1);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Restore(ref int cp, ref int st, int stackLen, ref int cfp, int slot, int value)
    {
        if (!_hasCalls || slot < _cfpSlot)
        {
            Unsafe.Add(ref cp, slot) = value;
        }
        else if (slot == _cfpSlot)
        {
            cfp = value;
        }
        else
        {
            Unsafe.Add(ref st, stackLen + (slot - _cfpSlot - 1)) = value;
        }
    }
}

// Builds the interpreted kernels of a plan: the kernel tier Auto attaches. No code is generated, so it is NativeAOT- and
// trim-safe on every target. The kernels are ordinary managed objects owned by the pattern and charged to its plan bytes.
internal static class InterpretedKernels
{
    // A conservative estimate of what both kernels retain: decoded instructions, per-node side tables and the search
    // values they build.
    internal static long EstimateBytes(CoreKernelPlan plan) => 512L + (long)plan.Nodes.Length * 160 * 2;

    internal static bool TryCreate(CoreKernelPlan plan, long maxAdditionalBytes, out CoreKernel? plain, out CoreKernel? capture,
        out long bytes, out string reason)
        => TryCreate(plan, maxAdditionalBytes, out plain, out capture, out _, out bytes, out reason);

    internal static bool TryCreate(CoreKernelPlan plan, long maxAdditionalBytes, out CoreKernel? plain, out CoreKernel? capture,
        out CoreMatchAtKernel? matchAt, out long bytes, out string reason)
    {
        plain = capture = null;
        matchAt = null;
        bytes = EstimateBytes(plan);
        if (bytes > maxAdditionalBytes)
        {
            reason = "The interpreted kernel exceeds the pattern plan memory limit.";
            return false;
        }

        var plainInterpreter = new CoreKernelInterpreter(plan, trackCaptures: false);
        plain = plainInterpreter.AsKernel();
        if (plan.GroupCount == 1)
        {
            capture = plain;
            matchAt = plainInterpreter.AsMatchAtKernel();
        }
        else
        {
            var captureInterpreter = new CoreKernelInterpreter(plan, trackCaptures: true);
            capture = captureInterpreter.AsKernel();
            matchAt = captureInterpreter.AsMatchAtKernel();
        }

        reason = string.Empty;
        return true;
    }
}
