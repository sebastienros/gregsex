#nullable enable

namespace GregsEx.IR;

// Set algebra on BMP character ranges kept sorted, disjoint and non-adjacent. Kernel plan builders resolve classes with
// it instead of evaluating every code unit.
internal static class CharacterRangeAlgebra
{
    internal const int BmpLast = 0xFFFF;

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
        if (!IsSorted(ranges))
        {
            ranges.Sort(static (a, b) => a.First.CompareTo(b.First));
        }

        var merged = new List<CharacterRange>(ranges.Count);
        foreach (var r in ranges)
        {
            if (merged.Count > 0 && r.First <= merged[merged.Count - 1].Last + 1)
            {
                var last = merged[merged.Count - 1];
                merged[merged.Count - 1] = new(last.First, Math.Max(last.Last, r.Last));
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
        if (!IsSorted(a) || !IsSorted(b))
        {
            var all = new List<CharacterRange>(a.Count + b.Count);
            all.AddRange(a);
            all.AddRange(b);
            return Normalize(all);
        }

        // Both sorted: merge by first code unit, coalescing as Normalize does.
        var merged = new List<CharacterRange>(a.Count + b.Count);
        int i = 0, j = 0;
        while (i < a.Count || j < b.Count)
        {
            var r = j >= b.Count || i < a.Count && a[i].First <= b[j].First ? a[i++] : b[j++];
            if (merged.Count > 0 && r.First <= merged[merged.Count - 1].Last + 1)
            {
                var last = merged[merged.Count - 1];
                merged[merged.Count - 1] = new(last.First, Math.Max(last.Last, r.Last));
            }
            else
            {
                merged.Add(r);
            }
        }

        return merged;
    }

    private static bool IsSorted(List<CharacterRange> ranges)
    {
        for (var i = 1; i < ranges.Count; i++)
        {
            if (ranges[i].First < ranges[i - 1].First)
            {
                return false;
            }
        }

        return true;
    }

    // A BMP membership bitmap: one bit per code unit, in BmpWords words.
    internal const int BmpWords = 0x10000 / 64;

    internal static void SetBit(Span<ulong> bits, int point) => bits[point >> 6] |= 1UL << (point & 63);

    internal static void SetRange(Span<ulong> bits, int first, int last)
    {
        int firstWord = first >> 6, lastWord = last >> 6;
        var firstMask = ulong.MaxValue << (first & 63);
        var lastMask = ulong.MaxValue >> (63 - (last & 63));
        if (firstWord == lastWord)
        {
            bits[firstWord] |= firstMask & lastMask;
            return;
        }

        bits[firstWord] |= firstMask;
        bits.Slice(firstWord + 1, lastWord - firstWord - 1).Fill(ulong.MaxValue);
        bits[lastWord] |= lastMask;
    }

    // The ranges a bitmap holds; bits[0] covers the code units from firstWord * 64.
    internal static List<CharacterRange> FromBits(ReadOnlySpan<ulong> bits, int firstWord = 0)
    {
        var ranges = new List<CharacterRange>();
        var start = -1;
        for (var w = 0; w < bits.Length; w++)
        {
            var word = bits[w];
            if (word == (start < 0 ? 0UL : ulong.MaxValue))
            {
                continue;
            }

            // Walk the word's transitions: the next set bit opens a range, the next clear bit closes it.
            var origin = (firstWord + w) << 6;
            var bit = 0;
            while (bit < 64)
            {
                var rest = (start < 0 ? word : ~word) >> bit;
                if (rest == 0)
                {
                    break;
                }

                bit += System.Numerics.BitOperations.TrailingZeroCount(rest);
                if (start < 0)
                {
                    start = origin + bit;
                }
                else
                {
                    ranges.Add(new(start, origin + bit - 1));
                    start = -1;
                }
            }
        }

        if (start >= 0)
        {
            ranges.Add(new(start, ((firstWord + bits.Length) << 6) - 1));
        }

        return ranges;
    }

    // The complement within the BMP.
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

        if (cursor <= BmpLast)
        {
            result.Add(new(cursor, BmpLast));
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

    internal static List<CharacterRange> Subtract(List<CharacterRange> a, List<CharacterRange> b) => Intersect(a, Complement(b));

    internal static bool Contains(List<CharacterRange> ranges, int point)
    {
        int lo = 0, hi = ranges.Count - 1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (point < ranges[mid].First)
            {
                hi = mid - 1;
            }
            else if (point > ranges[mid].Last)
            {
                lo = mid + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }

    internal static bool Intersects(List<CharacterRange> ranges, int first, int last)
    {
        foreach (var r in ranges)
        {
            if (r.First <= last && r.Last >= first)
            {
                return true;
            }
        }

        return false;
    }
}
