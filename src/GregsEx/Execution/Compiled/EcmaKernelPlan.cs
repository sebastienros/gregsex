#nullable enable
using GregsEx.Contracts;
using GregsEx.Contracts.Acceleration;
using GregsEx.Contracts.EcmaScript;
using GregsEx.IR;

namespace GregsEx.Execution.Compiled;

// ECMAScript front end of the kernel framework: translates the immutable semantic tree into the same backtracking
// instruction graph the RegularCore front end produces, so one kernel interpreter and one emitter (C#) serve both.
// Case-insensitivity and Unicode data are resolved here, once, into plain BMP classes; the kernel never sees them.
// Lookarounds are atomic frames around their body; a lookbehind body is generated in reverse with backward-reading
// consumers, as the interpreter matches it right to left. Constructs without a faithful instruction-graph image
// (backreferences, string sets, non-BMP literals, loops that may iterate on an empty match) make the pattern ineligible
// instead of approximating them.
internal static class EcmaKernelPlan
{
    // referenceClasses: build sets, the word class and caseless literals by evaluating every BMP code unit (the
    // reference), for parity tests.
    internal static bool TryCreate(EcmaProgram program, EcmaCaseTables tables, in LoweringLimits limits,
        out CoreKernelPlan? plan, out string reason, char[]? requiredSet = null, string? requiredLiteral = null,
        int requiredLiteralMinOffset = 0, bool referenceClasses = false)
    {
        plan = null;
        var builder = new Builder(program, tables, limits, referenceClasses);
        if (!builder.TryBuild(out var nodes, out reason))
        {
            return false;
        }

        var flags = program.Profile.Flags;
        return CoreKernelPlan.Analyze(nodes!, program.GroupCount, program.Profile.IsUnicodeAware, dotAll: false,
            sticky: (flags & EcmaScriptFlags.Sticky) != 0, limits, out plan, out reason, requiredSet, requiredLiteral,
            requiredLiteralMinOffset);
    }

    private sealed class Builder
    {
        private const int MaxClassRanges = 512;
        private readonly EcmaProgram _program;
        private readonly EcmaCaseTables _tables;
        private readonly bool _unicode;
        private readonly int _maxNodes;
        private readonly List<KernelNode> _nodes = [];
        private readonly Dictionary<(int Id, bool Fold), (CharacterClass Class, bool Sensitive)> _sets = [];
        private readonly Dictionary<(int Value, bool Fold), (CharacterClass? Class, bool Sensitive)> _literals = [];
        private readonly Dictionary<bool, CharacterClass> _words = [];
        private readonly ProfileDescriptor _descriptor;
        private readonly bool[] _nullable;
        private readonly bool _referenceClasses;
        private string? _failure;
        private bool _backward;

        internal Builder(EcmaProgram program, EcmaCaseTables tables, in LoweringLimits limits, bool referenceClasses)
        {
            _program = program;
            _tables = tables;
            _referenceClasses = referenceClasses;
            _unicode = program.Profile.IsUnicodeAware;
            _maxNodes = limits.MaxNodes / 16;
            ProfileDescriptor.TryCreate(new RegularCoreProfile(RegularCoreMode.Utf16CodeUnits), RegexInputKind.Utf16, out var descriptor, out _);
            _descriptor = descriptor!;
            _nullable = new bool[program.Nodes.Length];
            for (var i = 0; i < _nullable.Length; i++)
            {
                var n = program.Nodes[i];
                _nullable[i] = n.Kind switch
                {
                    EcmaNodeKind.Literal or EcmaNodeKind.Set => false,
                    EcmaNodeKind.Sequence => _nullable[n.X] && _nullable[n.Y],
                    EcmaNodeKind.Alternative => _nullable[n.X] || _nullable[n.Y],
                    EcmaNodeKind.Repeat => n.Min == 0 || _nullable[n.X],
                    EcmaNodeKind.Capture => _nullable[n.X],
                    _ => true
                };
            }
        }

        internal bool TryBuild(out KernelNode[]? nodes, out string reason)
        {
            nodes = null;
            reason = string.Empty;
            // Node 0 is the entry: it opens group 0 and falls into the pattern; the pattern ends by closing group 0.
            Alloc(default);
            var match = Alloc(new() { Op = KernelOp.Match });
            var end = Alloc(new() { Op = KernelOp.CaptureEnd, Operand = 0, Next = match });
            var body = Gen(_program.Root, end);
            if (_failure is not null)
            { reason = _failure; return false; }
            _nodes[0] = new() { Op = KernelOp.CaptureStart, Operand = 0, Next = body };
            nodes = [.. _nodes];
            return true;
        }

        private int Alloc(KernelNode node)
        {
            if (_nodes.Count >= _maxNodes)
            {
                Fail("The program exceeds the lowering node bound.");
            }
            else
            {
                _nodes.Add(node);
            }

            return _nodes.Count - 1;
        }

        private void Fail(string reason) => _failure ??= reason;

        private int Gen(int index, int next)
        {
            if (_failure is not null)
            {
                return next;
            }

            var n = _program.Nodes[index];
            var fold = (n.EffectiveFlags & EcmaScriptFlags.IgnoreCase) != 0;
            switch (n.Kind)
            {
                case EcmaNodeKind.Empty:
                    return next;
                case EcmaNodeKind.Literal:
                    return GenLiteral(n.Value, fold, next);
                case EcmaNodeKind.Set:
                    {
                        var set = _program.Sets[n.Value];
                        if (set.StringCount > 0)
                        { Fail("A set with string alternatives is not lowered."); return next; }
                        var (cls, sensitive) = ClassOf(n.Value, fold);
                        if (cls is null)
                        {
                            return next;
                        }

                        return Alloc(new() { Op = KernelOp.Class, Next = next, Class = cls, SurrogateSensitive = sensitive, Backward = _backward });
                    }
                case EcmaNodeKind.Sequence:
                    return _backward ? Gen(n.Y, Gen(n.X, next)) : Gen(n.X, Gen(n.Y, next));
                case EcmaNodeKind.Alternative:
                    {
                        var y = Gen(n.Y, next);
                        var x = Gen(n.X, next);
                        return Alloc(new() { Op = KernelOp.Split, Next = x, Alternate = y });
                    }
                case EcmaNodeKind.Capture:
                    {
                        // Matching backward, the group is entered at its end and left at its start.
                        var (enter, leave) = _backward ? (KernelOp.CaptureEnd, KernelOp.CaptureStart) : (KernelOp.CaptureStart, KernelOp.CaptureEnd);
                        var close = Alloc(new() { Op = leave, Operand = n.Value, Next = next });
                        var inner = Gen(n.X, close);
                        return Alloc(new() { Op = enter, Operand = n.Value, Next = inner });
                    }
                case EcmaNodeKind.Repeat:
                    return GenRepeat(n, next);
                case EcmaNodeKind.Start:
                    return (n.EffectiveFlags & EcmaScriptFlags.Multiline) != 0
                        ? Alloc(new() { Op = KernelOp.AssertLineStart, Next = next, Operand = 0 })
                        : Alloc(new() { Op = KernelOp.AssertStart, Next = next });
                case EcmaNodeKind.End:
                    return (n.EffectiveFlags & EcmaScriptFlags.Multiline) != 0
                        ? Alloc(new() { Op = KernelOp.AssertLineEnd, Next = next, Operand = 0 })
                        : Alloc(new() { Op = KernelOp.AssertEnd, Next = next });
                case EcmaNodeKind.WordBoundary:
                case EcmaNodeKind.NotWordBoundary:
                    {
                        var word = WordClass(fold && _unicode);
                        if (word is null)
                        {
                            return next;
                        }

                        return Alloc(new()
                        {
                            Op = n.Kind == EcmaNodeKind.WordBoundary ? KernelOp.WordBoundary : KernelOp.NotWordBoundary,
                            Next = next,
                            Class = word
                        });
                    }
                case EcmaNodeKind.Backreference:
                    Fail("Backreferences are not lowered.");
                    return next;
                case EcmaNodeKind.Lookahead:
                case EcmaNodeKind.NegativeLookahead:
                case EcmaNodeKind.Lookbehind:
                case EcmaNodeKind.NegativeLookbehind:
                    {
                        var look = Alloc(default);
                        var end = Alloc(new() { Op = KernelOp.LookEnd, Operand = look, Next = next });
                        var outer = _backward;
                        _backward = n.Kind is EcmaNodeKind.Lookbehind or EcmaNodeKind.NegativeLookbehind;
                        var inner = Gen(n.X, end);
                        _backward = outer;
                        var negative = n.Kind is EcmaNodeKind.NegativeLookahead or EcmaNodeKind.NegativeLookbehind;
                        var behind = n.Kind is EcmaNodeKind.Lookbehind or EcmaNodeKind.NegativeLookbehind;
                        if (_failure is null)
                        {
                            _nodes[look] = new() { Op = KernelOp.LookStart, Next = inner, Alternate = next, Operand = (negative ? LookFlags.Negative : 0) | (behind ? LookFlags.Behind : 0) };
                        }

                        return look;
                    }
                default:
                    Fail("Unknown node kind.");
                    return next;
            }
        }

        private int GenLiteral(int value, bool fold, int next)
        {
            if (value > 0xFFFF || (_unicode && value is >= 0xD800 and <= 0xDFFF))
            {
                Fail("A literal outside the BMP or a lone surrogate is not lowered.");
                return next;
            }
            if (!fold)
            {
                return Alloc(new() { Op = KernelOp.Literal, Next = next, Operand = value, Backward = _backward });
            }

            if (!_literals.TryGetValue((value, true), out var cached))
            {
                var members = _referenceClasses ? ReferenceFoldMembers(value, out var astral) : FoldMembers(value, out astral);
                if (members.Count == 1 && !astral)
                {
                    cached = (null, false);
                }
                else
                {
                    var ranges = ToRanges(members);
                    var cls = MakeClass(astral ? WithSurrogates(ranges) : ranges, out var ok);
                    cached = ok ? (cls, astral) : default;
                    if (!ok)
                    {
                        Fail("A case-insensitive literal class exceeds the class bound.");
                    }
                }
                _literals[(value, true)] = cached;
            }
            if (_failure is not null)
            {
                return next;
            }

            return cached.Class is null
                ? Alloc(new() { Op = KernelOp.Literal, Next = next, Operand = value, Backward = _backward })
                : Alloc(new() { Op = KernelOp.Class, Next = next, Class = cached.Class, SurrogateSensitive = cached.Sensitive, Backward = _backward });
        }

        private int GenRepeat(EcmaNode n, int next)
        {
            var child = _program.Nodes[n.X];
            var childNullable = _nullable[n.X];
            if (childNullable && n.Max != n.Min)
            {
                Fail("A loop whose body can match the empty string is not lowered.");
                return next;
            }
            int Body(int target)
            {
                var entry = Gen(n.X, target);
                if (_failure is null && child.CaptureCount > 0)
                {
                    entry = Alloc(new() { Op = KernelOp.Clear, Next = entry, Operand = child.FirstCapture, Count = child.CaptureCount });
                }

                return entry;
            }

            int tail;
            if (n.Max == -1)
            {
                var loop = Alloc(default);
                var body = Body(loop);
                _nodes[loop] = n.Lazy
                    ? new() { Op = KernelOp.Split, Next = next, Alternate = body }
                    : new() { Op = KernelOp.Split, Next = body, Alternate = next };
                tail = loop;
            }
            else
            {
                tail = next;
                for (long i = n.Max - n.Min; i > 0 && _failure is null; i--)
                {
                    var body = Body(tail);
                    tail = Alloc(n.Lazy
                        ? new() { Op = KernelOp.Split, Next = next, Alternate = body }
                        : new() { Op = KernelOp.Split, Next = body, Alternate = next });
                }
            }
            for (long i = n.Min; i > 0 && _failure is null; i--)
            {
                tail = Body(tail);
            }

            return tail;
        }

        // Canonicalize as the interpreter does: Unicode mode folds simple case, legacy mode uppercases.
        private ReadOnlySpan<EcmaCaseMapping> Mappings => _unicode ? _tables.UnicodeFold : _tables.LegacyUppercase;

        private int Canonical(int point)
        {
            var map = Mappings;
            int lo = 0, hi = map.Length - 1;
            while (lo <= hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (point < map[mid].Source)
                {
                    hi = mid - 1;
                }
                else if (point > map[mid].Source)
                {
                    lo = mid + 1;
                }
                else
                {
                    return map[mid].Target;
                }
            }
            return point;
        }

        private FoldIndex Index => FoldIndex.For(_tables, _unicode);

        // Every BMP code unit whose canonical form equals that of the literal, from the fold index: the code units that fold
        // to the literal's canonical form, that form itself unless it folds elsewhere, and the literal. A character above
        // the BMP that folds there too makes the class surrogate sensitive.
        private List<int> FoldMembers(int value, out bool astral)
        {
            var target = Canonical(value);
            var members = new List<int>();
            var index = Index;
            astral = index.AstralFoldsInto([new(target, target)]);
            index.AddSourcesOf(target, members);
            if (!index.IsSource(target) && target <= 0xFFFF)
            {
                members.Add(target);
            }

            if (!members.Contains(value))
            {
                members.Add(value);
            }

            members.Sort();
            return members;
        }

        private List<int> ReferenceFoldMembers(int value, out bool astral)
        {
            var target = Canonical(value);
            var members = new List<int>();
            var targetIsSource = false;
            astral = false;
            foreach (var m in Mappings)
            {
                if (m.Source == target)
                {
                    targetIsSource = true;
                }

                if (m.Target == target)
                {
                    if (m.Source <= 0xFFFF)
                    {
                        members.Add(m.Source);
                    }
                    else
                    {
                        astral = true;
                    }
                }
            }
            if (!targetIsSource && target <= 0xFFFF)
            {
                members.Add(target);
            }

            if (!members.Contains(value))
            {
                members.Add(value);
            }

            members.Sort();
            return members;
        }

        // A surrogate-sensitive class holds every surrogate, so that a scan over it stops nowhere inside a pair.
        private static List<CharacterRange> WithSurrogates(List<CharacterRange> ranges)
            => CharacterRangeAlgebra.Union(ranges, [new(0xD800, 0xDFFF)]);

        private static List<CharacterRange> ToRanges(List<int> sorted)
        {
            var ranges = new List<CharacterRange>();
            foreach (var c in sorted)
            {
                if (ranges.Count > 0 && ranges[^1].Last == c - 1)
                {
                    ranges[^1] = new(ranges[^1].First, c);
                }
                else if (ranges.Count == 0 || ranges[^1].Last < c)
                {
                    ranges.Add(new(c, c));
                }
            }
            return ranges;
        }

        private static List<CharacterRange> ToRanges(bool[] member)
        {
            var ranges = new List<CharacterRange>();
            for (var c = 0; c < member.Length; c++)
            {
                if (!member[c])
                {
                    continue;
                }

                var first = c;
                while (c + 1 < member.Length && member[c + 1])
                {
                    c++;
                }

                ranges.Add(new(first, c));
            }
            return ranges;
        }

        private CharacterClass? MakeClass(List<CharacterRange> positive, out bool ok)
        {
            // Pick the smaller of the set and its BMP complement; a negated class keeps dot-like sets compact.
            var complement = new List<CharacterRange>();
            var cursor = 0;
            foreach (var r in positive)
            {
                if (r.First > cursor)
                {
                    complement.Add(new(cursor, r.First - 1));
                }

                cursor = r.Last + 1;
            }
            if (cursor <= 0xFFFF)
            {
                complement.Add(new(cursor, 0xFFFF));
            }

            var negate = complement.Count < positive.Count;
            var chosen = negate ? complement : positive;
            ok = false;
            if (chosen.Count > MaxClassRanges)
            {
                return null;
            }

            var budget = new CompileBudget(new RegexCompileLimits());
            ok = CharacterClass.TryCreate(chosen.ToArray(), negate, _descriptor, ref budget, default, out var cls, out _);
            return cls;
        }

        private (CharacterClass? Class, bool Sensitive) ClassOf(int setId, bool fold)
        {
            if (_sets.TryGetValue((setId, fold), out var cached))
            {
                return cached;
            }

            var (ranges, sensitive) = _referenceClasses ? ReferenceSetMembers(setId, fold) : SetMembers(setId, fold);
            var cls = MakeClass(ranges, out var ok);
            if (!ok)
            { Fail("A character set exceeds the class bound."); return default; }
            return _sets[(setId, fold)] = (cls!, sensitive);
        }

        // The set's BMP ranges. Folding gives each code unit the case mapping touches the membership of what it maps to, and
        // leaves every other code unit as listed; in Unicode mode a set holding any surrogate holds all of them, and so does
        // one that a character above the BMP folds into.
        private (List<CharacterRange> Ranges, bool Sensitive) SetMembers(int setId, bool fold)
        {
            var set = _program.Sets[setId];
            var intervals = _program.Intervals.Slice(set.IntervalOffset, set.IntervalCount);
            var listed = new List<CharacterRange>(intervals.Length);
            var sensitive = false;
            foreach (var iv in intervals)
            {
                if (iv.Last > 0xFFFF)
                {
                    sensitive = true;
                }

                if (iv.First <= 0xFFFF)
                {
                    listed.Add(new(iv.First, Math.Min(iv.Last, 0xFFFF)));
                }
            }

            var ranges = CharacterRangeAlgebra.Normalize(listed);
            if (fold)
            {
                var folded = Index.Fold(ranges, sensitive ? intervals : default);
                sensitive |= Index.AstralFoldsInto(ranges);
                ranges = folded;
            }

            if (_unicode)
            {
                sensitive |= CharacterRangeAlgebra.Intersects(ranges, 0xD800, 0xDFFF);
                if (sensitive)
                {
                    ranges = WithSurrogates(ranges);
                }
            }

            return (ranges, sensitive);
        }

        private (List<CharacterRange> Ranges, bool Sensitive) ReferenceSetMembers(int setId, bool fold)
        {
            var set = _program.Sets[setId];
            var intervals = _program.Intervals.Slice(set.IntervalOffset, set.IntervalCount);
            var member = new bool[0x10000];
            var sensitive = false;
            foreach (var iv in intervals)
            {
                if (iv.Last > 0xFFFF)
                {
                    sensitive = true;
                }

                for (var c = iv.First; c <= Math.Min(iv.Last, 0xFFFF); c++)
                {
                    member[c] = true;
                }
            }
            if (fold)
            {
                var source = (bool[])member.Clone();
                foreach (var m in Mappings)
                {
                    if (m.Source <= 0xFFFF)
                    {
                        member[m.Source] = m.Target <= 0xFFFF && source[m.Target] || m.Target > 0xFFFF && ContainsPoint(intervals, m.Target);
                    }
                    else
                    {
                        sensitive |= m.Target <= 0xFFFF && source[m.Target];
                    }
                }
            }
            if (_unicode)
            {
                for (var c = 0xD800; c <= 0xDFFF; c++)
                {
                    sensitive |= member[c];
                }

                if (sensitive)
                {
                    Array.Fill(member, true, 0xD800, 0x800);
                }
            }

            return (ToRanges(member), sensitive);
        }

        internal static bool ContainsPoint(ReadOnlySpan<EcmaInterval> intervals, int point)
        {
            foreach (var iv in intervals)
            {
                if (point >= iv.First && point <= iv.Last)
                {
                    return true;
                }
            }

            return false;
        }

        // ASCII word characters; under Unicode ignoreCase the input is folded first, which also admits U+017F and U+212A.
        private CharacterClass? WordClass(bool fold)
        {
            if (_words.TryGetValue(fold, out var cached))
            {
                return cached;
            }

            var cls = MakeClass(_referenceClasses ? ReferenceWordMembers(fold) : WordMembers(fold), out var ok);
            if (!ok)
            { Fail("The word class exceeds the class bound."); return null; }
            return _words[fold] = cls!;
        }

        private List<CharacterRange> WordMembers(bool fold)
        {
            List<CharacterRange> ascii = [new('0', '9'), new('A', 'Z'), new('_', '_'), new('a', 'z')];
            if (!fold)
            {
                return ascii;
            }

            return Index.Fold(ascii, default);
        }

        private List<CharacterRange> ReferenceWordMembers(bool fold)
        {
            var member = new bool[0x10000];
            for (var c = 0; c < 128; c++)
            {
                member[c] = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_';
            }

            if (fold)
            {
                var ascii = (bool[])member.Clone();
                foreach (var m in Mappings)
                {
                    if (m.Source <= 0xFFFF)
                    {
                        member[m.Source] = m.Target < 128 && ascii[m.Target];
                    }
                }
            }

            return ToRanges(member);
        }
    }

    // A case-mapping table indexed by target, built once per case-table instance and kind (Unicode simple fold or legacy
    // uppercase): the code units that map to a canonical form, and a bitmap of every BMP code unit the mapping touches.
    private sealed class FoldIndex
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EcmaCaseTables, FoldIndex[]> s_indexes = new();
        private readonly EcmaCaseMapping[] _byTarget;
        private readonly int[] _sources;

        // The BMP code units the mapping touches, one bit each.
        private readonly ulong[] _touched = new ulong[CharacterRangeAlgebra.BmpWords];

        // The mappings from a BMP code unit to a code point above the BMP.
        private readonly EcmaCaseMapping[] _toAstral;

        // The BMP code units that a code point above the BMP maps to: U+00DF, for U+1DF95, since Unicode 18.
        private readonly int[] _fromAstral;

        private FoldIndex(ReadOnlySpan<EcmaCaseMapping> mappings)
        {
            _byTarget = mappings.ToArray();
            Array.Sort(_byTarget, (a, b) => a.Target != b.Target ? a.Target.CompareTo(b.Target) : a.Source.CompareTo(b.Source));
            var sources = new List<int>(mappings.Length);
            foreach (var m in mappings)
            {
                sources.Add(m.Source);
            }

            sources.Sort();
            _sources = sources.ToArray();
            foreach (var source in _sources)
            {
                if (source <= 0xFFFF)
                {
                    CharacterRangeAlgebra.SetBit(_touched, source);
                }
            }

            var toAstral = new List<EcmaCaseMapping>();
            var fromAstral = new List<int>();
            foreach (var m in mappings)
            {
                if (m.Source <= 0xFFFF && m.Target > 0xFFFF)
                {
                    toAstral.Add(m);
                }
                else if (m.Source > 0xFFFF && m.Target <= 0xFFFF)
                {
                    fromAstral.Add(m.Target);
                }
            }

            _toAstral = toAstral.ToArray();
            _fromAstral = fromAstral.ToArray();
        }

        internal static FoldIndex For(EcmaCaseTables tables, bool unicode)
            => s_indexes.GetValue(tables, static t => [new FoldIndex(t.LegacyUppercase), new FoldIndex(t.UnicodeFold)])[unicode ? 1 : 0];

        // Whether a code point above the BMP maps into the given BMP ranges.
        internal bool AstralFoldsInto(List<CharacterRange> ranges)
        {
            foreach (var target in _fromAstral)
            {
                if (CharacterRangeAlgebra.Intersects(ranges, target, target))
                {
                    return true;
                }
            }

            return false;
        }

        // The BMP code units that map to target.
        internal void AddSourcesOf(int target, List<int> into) => AddSources(target, target, into);

        // The given BMP ranges after folding: each code unit the mapping touches takes the membership of what it maps to (a
        // BMP target in the ranges, or a target above the BMP that the astral intervals hold); every other code unit keeps
        // its own. A bitmap of the BMP keeps this linear in the ranges, the mappings they reach and the bitmap's words.
        internal List<CharacterRange> Fold(List<CharacterRange> ranges, ReadOnlySpan<EcmaInterval> astral)
        {
            Span<ulong> bits = stackalloc ulong[CharacterRangeAlgebra.BmpWords];
            bits.Clear();

            // Only the words between the lowest and highest code unit set are read back.
            int low = bits.Length, high = -1;
            foreach (var r in ranges)
            {
                CharacterRangeAlgebra.SetRange(bits, r.First, r.Last);
                low = Math.Min(low, r.First >> 6);
                high = Math.Max(high, r.Last >> 6);
            }

            for (var w = low; w <= high; w++)
            {
                bits[w] &= ~_touched[w];
            }

            // The ranges are sorted, so the walk over the target-sorted mappings only moves forward.
            var next = 0;
            foreach (var r in ranges)
            {
                for (next = LowerBound(r.First, next); next < _byTarget.Length && _byTarget[next].Target <= r.Last; next++)
                {
                    Map(bits, _byTarget[next].Source, ref low, ref high);
                }
            }

            if (!astral.IsEmpty)
            {
                foreach (var m in _toAstral)
                {
                    if (Builder.ContainsPoint(astral, m.Target))
                    {
                        Map(bits, m.Source, ref low, ref high);
                    }
                }
            }

            return high < low ? [] : CharacterRangeAlgebra.FromBits(bits.Slice(low, high - low + 1), low);
        }

        private static void Map(Span<ulong> bits, int source, ref int low, ref int high)
        {
            if (source <= 0xFFFF)
            {
                CharacterRangeAlgebra.SetBit(bits, source);
                low = Math.Min(low, source >> 6);
                high = Math.Max(high, source >> 6);
            }
        }

        private void AddSources(int firstTarget, int lastTarget, List<int> into)
        {
            for (var i = LowerBound(firstTarget); i < _byTarget.Length && _byTarget[i].Target <= lastTarget; i++)
            {
                if (_byTarget[i].Source <= 0xFFFF)
                {
                    into.Add(_byTarget[i].Source);
                }
            }
        }

        private int LowerBound(int target) => LowerBound(target, 0);

        // The first index from start whose target is at least the given one: gallop from start, then search the last step.
        private int LowerBound(int target, int start)
        {
            int lo = start, step = 1;
            while (lo < _byTarget.Length && _byTarget[lo].Target < target)
            {
                start = lo + 1;
                lo += step;
                step <<= 1;
            }

            var hi = Math.Min(lo, _byTarget.Length);
            lo = start;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (_byTarget[mid].Target < target)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            return lo;
        }

        internal bool IsSource(int point) => Array.BinarySearch(_sources, point) >= 0;
    }
}
