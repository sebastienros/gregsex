#nullable enable
using GregsEx.Contracts;
using GregsEx.Contracts.Acceleration;
using GregsEx.Contracts.Pcre2;
using GregsEx.Execution.Pcre2.Kernel;
using GregsEx.Flavors.Pcre2.Tables;
using GregsEx.IR;

namespace GregsEx.Execution.Compiled;

// PCRE2 front end of the kernel framework, for a deliberately restricted subset: 16-bit subjects, LF newlines, and a tree made of
// literals, classes, dot, sequences, alternatives, greedy/lazy/possessive repeats, capture and atomic groups, the simple
// anchors, \G, and atomic lookaround assertions (look-behind only with fixed-length branches, stepped back by the branch
// length as the interpreter does). Everything else (non-atomic or variable-length assertions, backreferences, subroutines,
// conditionals, verbs, callouts, \K, \C, \R, graphemes, script runs) stays on the interpreter, which also remains the owner
// of resource-limit diagnostics.
// Atoms are resolved here, once, into exact BMP membership ranges from the interpreter's own character predicates, so case
// folding, UCP properties and character tables cannot drift from the interpreter. The predicates are evaluated only where
// membership can differ from a range bound: the 256 code units the character tables cover, the code points with case
// partners, and (once per process, cached) every BMP code point of a Unicode property or of the UCP word set; classes
// combine those ranges with set algebra. The reference path evaluates every code unit instead and must give the same plan.
internal static class Pcre2KernelPlan
{
    // referenceClasses: evaluate every BMP code unit per class (the predicate-by-predicate reference), for parity tests.
    internal static bool TryCreate(Pcre2Program program, in LoweringLimits limits, out CoreKernelPlan? plan, out string reason,
        bool referenceClasses = false)
    {
        plan = null;
        if (!IsEligible(program, out reason))
        {
            return false;
        }

        var builder = new Builder(program, limits, referenceClasses);
        // The program's profile also carries the anchoring PCRE2 infers for patterns that begin with ^, which is invisible
        // from an explicit PCRE2_ANCHORED. Both agree with an unanchored kernel only when every path starts with ^.
        if ((program.Profile.Flags & Pcre2CompileFlags.Anchored) != 0 && !builder.StartsAnchored(program.Root))
        {
            reason = "An anchored search that does not begin with ^ is not lowered.";
            return false;
        }
        if (!builder.TryBuild(out var nodes, out reason))
        {
            return false;
        }

        return CoreKernelPlan.Analyze(nodes!, program.GroupCount, scalars: false, dotAll: false, sticky: false, limits, out plan, out reason);
    }

    private static bool IsEligible(Pcre2Program program, out string reason)
    {
        reason = string.Empty;
        const Pcre2CompileFlags Unsupported = Pcre2CompileFlags.Endanchored | Pcre2CompileFlags.Firstline |
            Pcre2CompileFlags.MatchInvalidUtf | Pcre2CompileFlags.NoUtfCheck;
        if (!program.IsExecutable
            || program.Profile.Width != Pcre2CodeUnitWidth.Sixteen
            || program.Profile.Newline != Pcre2Newline.Lf
            || (program.Profile.Flags & Unsupported) != 0
            || program.PatternMatchFlags != 0
            || program.HasBackslashC
            || !program.Callouts.IsEmpty || !program.Controls.IsEmpty || !program.Marks.IsEmpty || !program.Conditions.IsEmpty
            || !program.References.IsEmpty || !program.ScanReferences.IsEmpty)
        {
            reason = "The PCRE2 profile or program uses features outside the compiled subset.";
            return false;
        }
        return true;
    }

    private sealed class Builder
    {
        private const int MaxClassRanges = 512;
        private readonly Pcre2Program _program;
        private readonly Pcre2Node[] _tree;
        private readonly int[] _children;
        private readonly bool[] _nullable;
        private readonly int _maxNodes;
        private readonly List<KernelNode> _nodes = [];
        private readonly Dictionary<(int, Pcre2CompileFlags, Pcre2ExtraFlags, int), CharacterClass> _sets = [];
        private readonly ProfileDescriptor _descriptor;
        private readonly bool _referenceClasses;
        private string? _failure;
        private bool _loopAtom;

        internal Builder(Pcre2Program program, in LoweringLimits limits, bool referenceClasses)
        {
            _program = program;
            _referenceClasses = referenceClasses;
            _tree = program.Nodes.ToArray();
            _children = program.Children.ToArray();
            _maxNodes = limits.MaxNodes / 16;
            ProfileDescriptor.TryCreate(new RegularCoreProfile(RegularCoreMode.Utf16CodeUnits), RegexInputKind.Utf16, out var descriptor, out _);
            _descriptor = descriptor!;
            _nullable = new bool[_tree.Length];
            for (var i = 0; i < _tree.Length; i++)
            {
                var n = _tree[i];
                var kids = Kids(n);
                bool all = true, any = false;
                foreach (var k in kids)
                { all &= _nullable[k]; any |= _nullable[k]; }
                _nullable[i] = n.Kind switch
                {
                    Pcre2NodeKind.Literal or Pcre2NodeKind.Class or Pcre2NodeKind.Dot => false,
                    Pcre2NodeKind.Sequence => all,
                    Pcre2NodeKind.Alternative => any,
                    Pcre2NodeKind.Repeat => n.Min == 0 || _nullable[kids[0]],
                    Pcre2NodeKind.Capture or Pcre2NodeKind.Atomic => _nullable[kids[0]],
                    _ => true
                };
            }
        }

        internal bool StartsAnchored(int index)
        {
            var n = _tree[index];
            var kids = Kids(n);
            switch (n.Kind)
            {
                case Pcre2NodeKind.AbsoluteStart:
                case Pcre2NodeKind.StartOffset:
                    return true;
                case Pcre2NodeKind.Start:
                    return (n.Flags & (Pcre2CompileFlags.Multiline | Pcre2CompileFlags.AltCircumflex)) == 0;
                case Pcre2NodeKind.Sequence:
                    return kids.Length > 0 && StartsAnchored(kids[0]);
                case Pcre2NodeKind.Alternative:
                    foreach (var k in kids)
                    {
                        if (!StartsAnchored(k))
                        {
                            return false;
                        }
                    }

                    return kids.Length > 0;
                case Pcre2NodeKind.Capture:
                    return StartsAnchored(kids[0]);
                case Pcre2NodeKind.Repeat:
                    return n.Min >= 1 && StartsAnchored(kids[0]);
                case Pcre2NodeKind.Assertion:
                    // PCRE2 infers anchoring through a leading positive look-ahead whose body is anchored.
                    return _program.Assertions[n.Operand].Kind == Pcre2AssertionKind.PositiveAhead && StartsAnchored(kids[0]);
                default:
                    return false;
            }
        }

        private ReadOnlySpan<int> Kids(Pcre2Node n) => _children.AsSpan(n.Children.Offset, n.Children.Count);

        internal bool TryBuild(out KernelNode[]? nodes, out string reason)
        {
            nodes = null;
            reason = string.Empty;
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

            var n = _tree[index];
            switch (n.Kind)
            {
                case Pcre2NodeKind.Empty:
                    return next;
                case Pcre2NodeKind.Literal:
                    return GenLiteral(n, next);
                case Pcre2NodeKind.Class:
                    return GenSet(n, n.Operand, next);
                case Pcre2NodeKind.Dot:
                    return GenSet(n, -1, next);
                case Pcre2NodeKind.Sequence:
                    {
                        var kids = Kids(n);
                        for (var i = kids.Length - 1; i >= 0 && _failure is null; i--)
                        {
                            next = Gen(kids[i], next);
                        }

                        return next;
                    }
                case Pcre2NodeKind.Alternative:
                    {
                        var kids = Kids(n);
                        var entry = Gen(kids[^1], next);
                        for (var i = kids.Length - 2; i >= 0 && _failure is null; i--)
                        {
                            var branch = Gen(kids[i], next);
                            entry = Alloc(new() { Op = KernelOp.Split, Next = branch, Alternate = entry });
                        }
                        return entry;
                    }
                case Pcre2NodeKind.Capture:
                    {
                        var number = _program.Groups[n.Operand].Number;
                        if (number == 0)
                        {
                            return Gen(Kids(n)[0], next);
                        }

                        var close = Alloc(new() { Op = KernelOp.CaptureEnd, Operand = number, Next = next });
                        var inner = Gen(Kids(n)[0], close);
                        return Alloc(new() { Op = KernelOp.CaptureStart, Operand = number, Next = inner });
                    }
                case Pcre2NodeKind.Repeat:
                    return GenRepeat(n, next);
                case Pcre2NodeKind.Atomic:
                    return GenAtomic(Kids(n)[0], next);
                case Pcre2NodeKind.AbsoluteStart:
                    return Alloc(new() { Op = KernelOp.AssertStart, Next = next });
                case Pcre2NodeKind.StartOffset:
                    return Alloc(new() { Op = KernelOp.AssertSearchStart, Next = next });
                case Pcre2NodeKind.Assertion:
                    return GenAssertion(index, n, next);
                case Pcre2NodeKind.Start:
                    if ((n.Flags & Pcre2CompileFlags.Multiline) == 0)
                    {
                        return Alloc(new() { Op = KernelOp.AssertStart, Next = next });
                    }

                    if ((n.Flags & Pcre2CompileFlags.AltCircumflex) != 0)
                    {
                        Fail("PCRE2_ALT_CIRCUMFLEX is not lowered.");
                        return next;
                    }
                    return Alloc(new() { Op = KernelOp.AssertLineStart, Next = next, Operand = 2 });
                case Pcre2NodeKind.AbsoluteEnd:
                    return Alloc(new() { Op = KernelOp.AssertEnd, Next = next });
                case Pcre2NodeKind.BeforeFinalNewline:
                    return Alloc(new() { Op = KernelOp.AssertLineEnd, Next = next, Operand = 3 });
                case Pcre2NodeKind.End:
                    if ((n.Flags & Pcre2CompileFlags.Multiline) != 0)
                    {
                        return Alloc(new() { Op = KernelOp.AssertLineEnd, Next = next, Operand = 1 });
                    }

                    return (n.Flags & Pcre2CompileFlags.DollarEndonly) != 0
                        ? Alloc(new() { Op = KernelOp.AssertEnd, Next = next })
                        : Alloc(new() { Op = KernelOp.AssertLineEnd, Next = next, Operand = 3 });
                case Pcre2NodeKind.WordBoundary:
                case Pcre2NodeKind.NotWordBoundary:
                    {
                        var cls = SetOf(n, -2);
                        if (cls is null)
                        {
                            return next;
                        }

                        return Alloc(new()
                        {
                            Op = n.Kind == Pcre2NodeKind.WordBoundary ? KernelOp.WordBoundary : KernelOp.NotWordBoundary,
                            Next = next,
                            Class = cls
                        });
                    }
                default:
                    Fail($"The PCRE2 node kind {n.Kind} is not lowered.");
                    return next;
            }
        }

        // Lookaround is an atomic frame around its body. A look-behind branch steps back its fixed length and then matches
        // forward to the assertion's position, as the interpreter rewinds; every top-level branch has its own length.
        private int GenAssertion(int index, Pcre2Node n, int next)
        {
            var assertion = _program.Assertions[n.Operand];
            if (assertion.Kind is Pcre2AssertionKind.NonAtomicAhead or Pcre2AssertionKind.NonAtomicBehind)
            {
                Fail("Non-atomic assertions are not lowered.");
                return next;
            }
            var behind = assertion.Kind is Pcre2AssertionKind.PositiveBehind or Pcre2AssertionKind.NegativeBehind;
            var negative = assertion.Kind is Pcre2AssertionKind.NegativeAhead or Pcre2AssertionKind.NegativeBehind;
            if (behind && (assertion.VariableLength || !_program.HasLookbehindMetadata && assertion.MinimumLength != assertion.MaximumLength))
            {
                Fail("Variable-length look-behind assertions are not lowered.");
                return next;
            }
            var look = Alloc(default);
            var end = Alloc(new() { Op = KernelOp.LookEnd, Operand = look, Next = next });
            var child = Kids(n)[0];
            int inner;
            if (!behind)
            {
                inner = Gen(child, end);
            }
            else
            {
                var alternative = _tree[child].Kind == Pcre2NodeKind.Alternative;
                var count = alternative ? _tree[child].Children.Count : 1;
                var first = 0;
                if (_program.HasLookbehindMetadata)
                {
                    var branches = _program.LookbehindBranches;
                    while (first < branches.Length && branches[first].AssertionNode < index)
                    {
                        first++;
                    }
                }
                inner = -1;
                for (var ordinal = count - 1; ordinal >= 0 && _failure is null; ordinal--)
                {
                    var branch = alternative ? _children[_tree[child].Children.Offset + ordinal] : child;
                    var length = _program.HasLookbehindMetadata ? _program.LookbehindBranches[first + ordinal].MaximumLength : assertion.MaximumLength;
                    var body = Gen(branch, end);
                    var entry = length == 0 ? body : Alloc(new() { Op = KernelOp.StepBack, Count = length, Next = body });
                    inner = inner < 0 ? entry : Alloc(new() { Op = KernelOp.Split, Next = entry, Alternate = inner });
                }
            }
            if (_failure is null)
            {
                _nodes[look] = new() { Op = KernelOp.LookStart, Next = inner, Alternate = next, Operand = (negative ? LookFlags.Negative : 0) | (behind ? LookFlags.Behind : 0) };
            }

            return look;
        }

        private int GenLiteral(Pcre2Node n, int next)
        {
            if (n.Operand > 0xFFFF)
            {
                Fail("A literal outside the BMP is not lowered.");
                return next;
            }
            var loopAtom = _loopAtom;
            _loopAtom = false;
            if ((n.Flags & Pcre2CompileFlags.Caseless) == 0 && !loopAtom)
            {
                return Alloc(new() { Op = KernelOp.Literal, Next = next, Operand = n.Operand });
            }

            var data = Pcre2Data.Instance.Bind(_program.Profile.CharacterTables);
            var members = _referenceClasses ? ReferenceLiteral(n, data) : LiteralRanges(n, data);
            if (members.Count == 1 && members[0].First == n.Operand && members[0].Last == n.Operand && !loopAtom)
            {
                return Alloc(new() { Op = KernelOp.Literal, Next = next, Operand = n.Operand });
            }

            var cls = MakeClass(members);
            if (cls is null)
            {
                return next;
            }

            return Alloc(new() { Op = KernelOp.Class, Next = next, Class = cls });
        }

        private int GenSet(Pcre2Node n, int id, int next)
        {
            var cls = SetOf(n, id);
            return cls is null ? next : Alloc(new() { Op = KernelOp.Class, Next = next, Class = cls });
        }

        // id >= 0: a PCRE2 class table entry; -1: dot; -2: the word-character set.
        private CharacterClass? SetOf(Pcre2Node n, int id)
        {
            if (_failure is not null)
            {
                return null;
            }

            var key = (id, n.Flags, n.ExtraFlags, 0);
            if (_sets.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var data = Pcre2Data.Instance.Bind(_program.Profile.CharacterTables);
            var cls = MakeClass(_referenceClasses ? ReferenceSet(n, id, data) : SetRanges(n, id, data));
            if (cls is not null)
            {
                _sets[key] = cls;
            }

            return cls;
        }

        // positive: the members as sorted, disjoint, non-adjacent BMP ranges.
        private CharacterClass? MakeClass(List<CharacterRange> positive)
        {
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
            if (chosen.Count > MaxClassRanges)
            {
                Fail("A character class exceeds the class bound.");
                return null;
            }
            var budget = new CompileBudget(new RegexCompileLimits());
            if (!CharacterClass.TryCreate(chosen.ToArray(), negate, _descriptor, ref budget, default, out var cls, out _))
            {
                Fail("A character class could not be built.");
                return null;
            }
            return cls;
        }

        // An atomic group is a frame whose body keeps its end position and whose choices are dropped once it matched.
        private int GenAtomic(int child, int next)
        {
            var look = Alloc(default);
            var end = Alloc(new() { Op = KernelOp.LookEnd, Operand = look, Next = next, Count = 1 });
            var inner = Gen(child, end);
            if (_failure is null)
            {
                _nodes[look] = new() { Op = KernelOp.LookStart, Next = inner, Alternate = -1, Operand = LookFlags.Atomic, Count = 1 };
            }

            return look;
        }

        private int GenRepeat(Pcre2Node n, int next)
        {
            var child = Kids(n)[0];
            var possessive = n.Quantifier == Pcre2Quantifier.Possessive;
            // An unbounded possessive loop over one unit (including the interpreter's automatic possessification) is an
            // atomic class run; any other possessive repeat is the greedy repeat inside an atomic group, as PCRE2 compiles it.
            if (possessive && (n.Max >= 0 || _tree[child].Kind is not (Pcre2NodeKind.Literal or Pcre2NodeKind.Class or Pcre2NodeKind.Dot)))
            {
                var look = Alloc(default);
                var end = Alloc(new() { Op = KernelOp.LookEnd, Operand = look, Next = next, Count = 1 });
                var inner = GenRepeat(n with { Quantifier = Pcre2Quantifier.Greedy }, end);
                if (_failure is null)
                {
                    _nodes[look] = new() { Op = KernelOp.LookStart, Next = inner, Alternate = -1, Operand = LookFlags.Atomic, Count = 1 };
                }

                return look;
            }
            _loopAtom = _tree[child].Kind == Pcre2NodeKind.Literal;
            if (_nullable[child] && n.Max != n.Min)
            {
                Fail("A loop whose body can match the empty string is not lowered.");
                return next;
            }
            var lazy = n.Quantifier == Pcre2Quantifier.Lazy;
            // The interpreter keeps the previous iteration's captures, so the body has no Clear.
            int tail;
            if (n.Max < 0)
            {
                var loop = Alloc(default);
                var body = Gen(child, loop);
                _nodes[loop] = lazy
                    ? new() { Op = KernelOp.Split, Next = next, Alternate = body }
                    : new() { Op = KernelOp.Split, Next = body, Alternate = next, Possessive = possessive };
                tail = loop;
            }
            else
            {
                tail = next;
                for (var i = (long)n.Max - n.Min; i > 0 && _failure is null; i--)
                {
                    var body = Gen(child, tail);
                    tail = Alloc(lazy
                        ? new() { Op = KernelOp.Split, Next = next, Alternate = body }
                        : new() { Op = KernelOp.Split, Next = body, Alternate = next });
                }
            }
            for (long i = n.Min; i > 0 && _failure is null; i--)
            {
                tail = Gen(child, tail);
            }

            return tail;
        }

        // The members of a caseless literal. Only these can equal it: itself, its other case and case set, the 256 code
        // units the character tables fold, and the Turkish i forms.
        private static List<CharacterRange> LiteralRanges(Pcre2Node n, Pcre2DataView data)
        {
            var record = Pcre2CharacterOps.Record(n.Operand, data);
            var candidates = new List<int>(260 + record.CaseSetCount) { n.Operand, n.Operand + record.OtherCaseDelta, 0x130, 0x131 };
            for (var c = 0; c <= 0xFF; c++)
            {
                candidates.Add(c);
            }

            foreach (var equivalent in data.CaseSets.Slice(record.CaseSetOffset, record.CaseSetCount))
            {
                candidates.Add(equivalent);
            }

            var members = new List<int>();
            foreach (var c in candidates)
            {
                if (c is >= 0 and <= 0xFFFF && EqualUncharged(n.Operand, c, n.Flags, n.ExtraFlags, data))
                {
                    members.Add(c);
                }
            }

            return Ranges.FromMembers(members);
        }

        private static List<CharacterRange> ReferenceLiteral(Pcre2Node n, Pcre2DataView data)
        {
            var members = new List<int>();
            for (var c = 0; c <= 0xFFFF; c++)
            {
                if (EqualUncharged(n.Operand, c, n.Flags, n.ExtraFlags, data))
                {
                    members.Add(c);
                }
            }

            return Ranges.FromMembers(members);
        }

        // id >= 0: a PCRE2 class table entry; -1: dot; -2: the word-character set.
        private List<CharacterRange> SetRanges(Pcre2Node n, int id, Pcre2DataView data)
        {
            if (id == -1)
            {
                return (n.Flags & Pcre2CompileFlags.Dotall) != 0 ? [new(0, 0xFFFF)] : [new(0, '\n' - 1), new('\n' + 1, 0xFFFF)];
            }

            if (id == -2)
            {
                if ((n.Flags & Pcre2CompileFlags.Ucp) != 0 && (n.ExtraFlags & Pcre2ExtraFlags.AsciiBsw) == 0)
                {
                    return [.. Ranges.UcpWord(data)];
                }

                var word = new List<int>();
                for (var c = 0; c <= 0xFF; c++)
                {
                    if (Pcre2CharacterOps.Word(c, n.Flags, n.ExtraFlags, data))
                    {
                        word.Add(c);
                    }
                }

                return Ranges.FromMembers(word);
            }

            // ClassUncharged's evaluation order, item by item, on ranges.
            var items = new List<CharacterRange>[id + 1];
            for (var i = 0; i <= id; i++)
            {
                var item = _program.Classes[i];
                items[i] = item.Kind switch
                {
                    Pcre2ClassKind.Intervals => IntervalRanges(_program.Intervals.Slice(item.Intervals.Offset, item.Intervals.Count),
                        n.Flags, n.ExtraFlags, data),
                    Pcre2ClassKind.Property => [.. Ranges.Property(item.Property, data)],
                    Pcre2ClassKind.TableClass => TableRanges(item.TableClass, n.Flags, data),
                    Pcre2ClassKind.Union => Ranges.Union(items[item.Left], items[item.Right]),
                    Pcre2ClassKind.Intersection => Ranges.Intersect(items[item.Left], items[item.Right]),
                    Pcre2ClassKind.Subtraction => Ranges.Intersect(items[item.Left], Ranges.Complement(items[item.Right])),
                    Pcre2ClassKind.SymmetricDifference => Ranges.Union(
                        Ranges.Intersect(items[item.Left], Ranges.Complement(items[item.Right])),
                        Ranges.Intersect(items[item.Right], Ranges.Complement(items[item.Left]))),
                    Pcre2ClassKind.Complement => Ranges.Complement(items[item.Left]),
                    _ => throw new InvalidOperationException("Unknown class operation.")
                };
            }

            return items[id];
        }

        private List<CharacterRange> ReferenceSet(Pcre2Node n, int id, Pcre2DataView data)
        {
            var members = new List<int>();
            for (var c = 0; c <= 0xFFFF; c++)
            {
                var member = id switch
                {
                    -1 => (n.Flags & Pcre2CompileFlags.Dotall) != 0 || c != '\n',
                    -2 => Pcre2CharacterOps.Word(c, n.Flags, n.ExtraFlags, data),
                    _ => ClassUncharged(n, id, c, data)
                };
                if (member)
                {
                    members.Add(c);
                }
            }

            return Ranges.FromMembers(members);
        }

        // The table classes cover the 256 code units the character tables describe; nothing above is a member.
        private static List<CharacterRange> TableRanges(int table, Pcre2CompileFlags flags, Pcre2DataView data)
        {
            var members = new List<int>();
            for (var c = 0; c <= 0xFF; c++)
            {
                if (TableUncharged(c, table, flags, data))
                {
                    members.Add(c);
                }
            }

            return Ranges.FromMembers(members);
        }

        // The listed intervals, plus, when caseless, the code points a fold maps into them: only the 256 code units the
        // character tables flip, the code points with case partners, and the Turkish i forms can be such code points.
        private static List<CharacterRange> IntervalRanges(ReadOnlySpan<Pcre2Interval> intervals, Pcre2CompileFlags flags,
            Pcre2ExtraFlags extra, Pcre2DataView data)
        {
            var listed = new List<CharacterRange>(intervals.Length);
            foreach (var interval in intervals)
            {
                if (interval.First <= 0xFFFF)
                {
                    listed.Add(new(interval.First, Math.Min(interval.Last, 0xFFFF)));
                }
            }

            listed = Ranges.Normalize(listed);
            if ((flags & Pcre2CompileFlags.Caseless) == 0)
            {
                return listed;
            }

            var folded = new List<int>();
            for (var c = 0; c <= 0xFF; c++)
            {
                if (IntervalsUncharged(intervals, c, flags, extra, data))
                {
                    folded.Add(c);
                }
            }

            foreach (var c in Ranges.Cased(data))
            {
                if (c > 0xFF && IntervalsUncharged(intervals, c, flags, extra, data))
                {
                    folded.Add(c);
                }
            }

            foreach (var c in (ReadOnlySpan<int>)[0x130, 0x131])
            {
                if (IntervalsUncharged(intervals, c, flags, extra, data))
                {
                    folded.Add(c);
                }
            }

            return Ranges.Union(listed, Ranges.FromMembers(folded));
        }

        // The interpreter's character predicates without the work charging.
        private static bool EqualUncharged(int expected, int actual, Pcre2CompileFlags flags, Pcre2ExtraFlags extra, Pcre2DataView data)
        {
            if (expected == actual)
            {
                return true;
            }

            if ((flags & Pcre2CompileFlags.Caseless) == 0)
            {
                return false;
            }

            if ((extra & Pcre2ExtraFlags.CaselessRestrict) != 0 && (expected < 128) != (actual < 128))
            {
                return false;
            }

            if ((extra & Pcre2ExtraFlags.TurkishCasing) != 0)
            {
                if (expected is 0x49 or 0x131)
                {
                    return actual is 0x49 or 0x131;
                }

                if (expected is 0x69 or 0x130)
                {
                    return actual is 0x69 or 0x130;
                }
            }
            if ((flags & (Pcre2CompileFlags.Utf | Pcre2CompileFlags.Ucp | Pcre2CompileFlags.MatchInvalidUtf)) == 0)
            {
                return expected <= 255 && actual <= 255 && data.LowByteTables[Pcre2DataAbi.LowerOffset + expected] ==
                    data.LowByteTables[Pcre2DataAbi.LowerOffset + actual];
            }

            var record = Pcre2CharacterOps.Record(expected, data);
            if (expected < 128 && (record.CaseSetCount == 0 || (extra & Pcre2ExtraFlags.CaselessRestrict) != 0))
            {
                return actual <= 255 && data.LowByteTables[Pcre2DataAbi.LowerOffset + expected] ==
                    data.LowByteTables[Pcre2DataAbi.LowerOffset + actual];
            }

            if (expected + record.OtherCaseDelta == actual)
            {
                return true;
            }

            foreach (var equivalent in data.CaseSets.Slice(record.CaseSetOffset, record.CaseSetCount))
            {
                if (equivalent == actual)
                {
                    return true;
                }
            }

            return false;
        }

        private bool ClassUncharged(Pcre2Node node, int id, int cp, Pcre2DataView data)
        {
            var scratch = id < 128 ? stackalloc byte[id + 1] : new byte[id + 1];
            for (var i = 0; i <= id; i++)
            {
                var item = _program.Classes[i];
                var value = item.Kind switch
                {
                    Pcre2ClassKind.Intervals => IntervalsUncharged(_program.Intervals.Slice(item.Intervals.Offset, item.Intervals.Count),
                        cp, node.Flags, node.ExtraFlags, data),
                    Pcre2ClassKind.Property => Pcre2CharacterOps.Property(cp, item.Property, data),
                    Pcre2ClassKind.TableClass => TableUncharged(cp, item.TableClass, node.Flags, data),
                    Pcre2ClassKind.Union => scratch[item.Left] != 0 || scratch[item.Right] != 0,
                    Pcre2ClassKind.Intersection => scratch[item.Left] != 0 && scratch[item.Right] != 0,
                    Pcre2ClassKind.Subtraction => scratch[item.Left] != 0 && scratch[item.Right] == 0,
                    Pcre2ClassKind.SymmetricDifference => (scratch[item.Left] != 0) != (scratch[item.Right] != 0),
                    Pcre2ClassKind.Complement => scratch[item.Left] == 0,
                    _ => throw new InvalidOperationException("Unknown class operation.")
                };
                scratch[i] = value ? (byte)1 : (byte)0;
            }
            return scratch[id] != 0;
        }

        private static bool TableUncharged(int cp, int table, Pcre2CompileFlags flags, Pcre2DataView data)
        {
            if (cp > 255)
            {
                return false;
            }

            var original = (data.LowByteTables[Pcre2DataAbi.ClassOffset + table * 32 + cp / 8] & (1 << (cp % 8))) != 0;
            if (original || (flags & Pcre2CompileFlags.Caseless) == 0 || table is not (3 or 4))
            {
                return original;
            }

            var other = table == 3 ? 4 : 3;
            return (data.LowByteTables[Pcre2DataAbi.ClassOffset + other * 32 + cp / 8] & (1 << (cp % 8))) != 0;
        }

        private static bool IntervalsUncharged(ReadOnlySpan<Pcre2Interval> intervals, int cp, Pcre2CompileFlags flags,
            Pcre2ExtraFlags extra, Pcre2DataView data)
        {
            if (Contains(intervals, cp))
            {
                return true;
            }

            if ((flags & Pcre2CompileFlags.Caseless) == 0)
            {
                return false;
            }

            if ((extra & Pcre2ExtraFlags.TurkishCasing) != 0 && cp is 0x49 or 0x69 or 0x130 or 0x131)
            {
                var partner = cp switch { 0x49 => 0x131, 0x131 => 0x49, 0x69 => 0x130, _ => 0x69 };
                return Contains(intervals, partner);
            }
            if ((flags & (Pcre2CompileFlags.Utf | Pcre2CompileFlags.Ucp | Pcre2CompileFlags.MatchInvalidUtf)) == 0)
            {
                return cp <= 255 && Contains(intervals, data.LowByteTables[Pcre2DataAbi.FlipOffset + cp]);
            }

            var record = Pcre2CharacterOps.Record(cp, data);
            var other = cp + record.OtherCaseDelta;
            if (((extra & Pcre2ExtraFlags.CaselessRestrict) == 0 || (cp < 128) == (other < 128)) && Contains(intervals, other))
            {
                return true;
            }

            foreach (var equivalent in data.CaseSets.Slice(record.CaseSetOffset, record.CaseSetCount))
            {
                if (((extra & Pcre2ExtraFlags.CaselessRestrict) == 0 || (cp < 128) == (equivalent < 128)) && Contains(intervals, equivalent))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool Contains(ReadOnlySpan<Pcre2Interval> intervals, int cp)
        {
            int low = 0, high = intervals.Length - 1;
            while (low <= high)
            {
                var mid = low + (high - low) / 2;
                var item = intervals[mid];
                if (cp < item.First)
                {
                    high = mid - 1;
                }
                else if (cp > item.Last)
                {
                    low = mid + 1;
                }
                else
                {
                    return true;
                }
            }
            return false;
        }
    }

    // Sorted, disjoint, non-adjacent BMP ranges, and the process-wide caches of the ranges that need every BMP code point.
    // The Unicode tables are static data, so the caches hold one entry per property (a bounded set) and one UCP word set.
    private static class Ranges
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Pcre2PropertyKey, CharacterRange[]> s_properties = new();
        private static CharacterRange[]? s_ucpWord;
        private static int[]? s_cased;

        internal static List<CharacterRange> FromMembers(List<int> members)
        {
            members.Sort();
            var ranges = new List<CharacterRange>();
            for (var i = 0; i < members.Count; i++)
            {
                var first = members[i];
                var last = first;
                while (i + 1 < members.Count && members[i + 1] <= last + 1)
                {
                    last = Math.Max(last, members[++i]);
                }

                ranges.Add(new(first, last));
            }

            return ranges;
        }

        internal static List<CharacterRange> Normalize(List<CharacterRange> ranges)
        {
            ranges.Sort((a, b) => a.First.CompareTo(b.First));
            var merged = new List<CharacterRange>(ranges.Count);
            foreach (var r in ranges)
            {
                if (merged.Count > 0 && r.First <= merged[^1].Last + 1)
                {
                    merged[^1] = new(merged[^1].First, Math.Max(merged[^1].Last, r.Last));
                }
                else
                {
                    merged.Add(r);
                }
            }

            return merged;
        }

        internal static List<CharacterRange> Union(List<CharacterRange> a, List<CharacterRange> b)
        {
            var all = new List<CharacterRange>(a.Count + b.Count);
            all.AddRange(a);
            all.AddRange(b);
            return Normalize(all);
        }

        internal static List<CharacterRange> Complement(List<CharacterRange> a)
        {
            var result = new List<CharacterRange>(a.Count + 1);
            var cursor = 0;
            foreach (var r in a)
            {
                if (r.First > cursor)
                {
                    result.Add(new(cursor, r.First - 1));
                }

                cursor = r.Last + 1;
            }

            if (cursor <= 0xFFFF)
            {
                result.Add(new(cursor, 0xFFFF));
            }

            return result;
        }

        internal static List<CharacterRange> Intersect(List<CharacterRange> a, List<CharacterRange> b)
        {
            var result = new List<CharacterRange>();
            int i = 0, j = 0;
            while (i < a.Count && j < b.Count)
            {
                var first = Math.Max(a[i].First, b[j].First);
                var last = Math.Min(a[i].Last, b[j].Last);
                if (first <= last)
                {
                    result.Add(new(first, last));
                }

                if (a[i].Last < b[j].Last)
                {
                    i++;
                }
                else
                {
                    j++;
                }
            }

            return result;
        }

        internal static CharacterRange[] Property(Pcre2PropertyKey property, Pcre2DataView data)
        {
            if (s_properties.TryGetValue(property, out var cached))
            {
                return cached;
            }

            var members = new List<int>();
            for (var c = 0; c <= 0xFFFF; c++)
            {
                if (Pcre2CharacterOps.Property(c, property, data))
                {
                    members.Add(c);
                }
            }

            return s_properties.GetOrAdd(property, FromMembers(members).ToArray());
        }

        internal static CharacterRange[] UcpWord(Pcre2DataView data)
        {
            if (Volatile.Read(ref s_ucpWord) is { } cached)
            {
                return cached;
            }

            var members = new List<int>();
            for (var c = 0; c <= 0xFFFF; c++)
            {
                if (Pcre2CharacterOps.Word(c, Pcre2CompileFlags.Ucp, Pcre2ExtraFlags.None, data))
                {
                    members.Add(c);
                }
            }

            var ranges = FromMembers(members).ToArray();
            return Interlocked.CompareExchange(ref s_ucpWord, ranges, null) ?? ranges;
        }

        // The BMP code points with a case partner (another case or a case set): the only ones a caseless fold can move.
        internal static int[] Cased(Pcre2DataView data)
        {
            if (Volatile.Read(ref s_cased) is { } cached)
            {
                return cached;
            }

            var members = new List<int>();
            for (var c = 0; c <= 0xFFFF; c++)
            {
                var record = Pcre2CharacterOps.Record(c, data);
                if (record.OtherCaseDelta != 0 || record.CaseSetCount != 0)
                {
                    members.Add(c);
                }
            }

            var cased = members.ToArray();
            return Interlocked.CompareExchange(ref s_cased, cased, null) ?? cased;
        }
    }
}
