using GregsEx.IR;
using Xunit;

namespace GregsEx.Tests.IR;

// Kernel plan builders resolve classes with the BMP range algebra. Each operation must agree with a per-code-unit model,
// including at word boundaries of the bitmap and at both ends of the BMP.
public class CharacterRangeAlgebraTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void OperationsMatchAPerCodeUnitModel(int seed)
    {
        var random = new Random(seed);
        Span<ulong> bits = stackalloc ulong[CharacterRangeAlgebra.BmpWords];
        for (var round = 0; round < 50; round++)
        {
            var a = RandomRanges(random);
            var b = RandomRanges(random);
            var modelA = Model(a);
            var modelB = Model(b);

            Assert.Equal(Expected(c => modelA[c]), CharacterRangeAlgebra.Normalize([.. a]));
            Assert.Equal(Expected(c => modelA[c] || modelB[c]), CharacterRangeAlgebra.Union([.. a], [.. b]));
            Assert.Equal(Expected(c => modelA[c] || modelB[c]), CharacterRangeAlgebra.Union(Expected(c => modelA[c]), Expected(c => modelB[c])));
            Assert.Equal(Expected(c => !modelA[c]), CharacterRangeAlgebra.Complement(Expected(c => modelA[c])));
            Assert.Equal(Expected(c => modelA[c] && modelB[c]), CharacterRangeAlgebra.Intersect(Expected(c => modelA[c]), Expected(c => modelB[c])));

            bits.Clear();
            foreach (var r in a)
            {
                CharacterRangeAlgebra.SetRange(bits, r.First, r.Last);
            }

            foreach (var r in b)
            {
                CharacterRangeAlgebra.SetBit(bits, r.First);
            }

            var expected = Expected(c => modelA[c] || b.Exists(r => r.First == c));
            Assert.Equal(expected, CharacterRangeAlgebra.FromBits(bits));

            // A window of the bitmap reads back the same ranges, clipped to the window's words.
            var firstWord = random.Next(CharacterRangeAlgebra.BmpWords);
            var lastWord = random.Next(firstWord, CharacterRangeAlgebra.BmpWords);
            var window = CharacterRangeAlgebra.Intersect(expected, [new(firstWord << 6, ((lastWord + 1) << 6) - 1)]);
            Assert.Equal(window, CharacterRangeAlgebra.FromBits(bits.Slice(firstWord, lastWord - firstWord + 1), firstWord));
        }
    }

    [Fact]
    public void BitmapCoversTheWholeBmpAndItsEnds()
    {
        Span<ulong> bits = stackalloc ulong[CharacterRangeAlgebra.BmpWords];
        bits.Clear();
        Assert.Empty(CharacterRangeAlgebra.FromBits(bits));

        CharacterRangeAlgebra.SetRange(bits, 0, CharacterRangeAlgebra.BmpLast);
        Assert.Equal([new CharacterRange(0, 0xFFFF)], CharacterRangeAlgebra.FromBits(bits));

        bits.Clear();
        CharacterRangeAlgebra.SetBit(bits, 0);
        CharacterRangeAlgebra.SetRange(bits, 63, 64);
        CharacterRangeAlgebra.SetRange(bits, 127, 127);
        CharacterRangeAlgebra.SetBit(bits, 0xFFFF);
        Assert.Equal([new CharacterRange(0, 0), new CharacterRange(63, 64), new CharacterRange(127, 127), new CharacterRange(0xFFFF, 0xFFFF)],
            CharacterRangeAlgebra.FromBits(bits));
    }

    private static List<CharacterRange> RandomRanges(Random random)
    {
        // Unsorted and overlapping, with some ranges hugging word boundaries and the ends of the BMP.
        var ranges = new List<CharacterRange>();
        var count = random.Next(0, 12);
        for (var i = 0; i < count; i++)
        {
            var first = random.Next(4) switch
            {
                0 => random.Next(0x10000),
                1 => random.Next(0x400) << 6,
                2 => (random.Next(1, 0x401) << 6) - 1,
                _ => random.Next(2) == 0 ? 0 : 0xFFFF - random.Next(3),
            };
            var length = random.Next(3) == 0 ? random.Next(0x2000) : random.Next(130);
            ranges.Add(new(first, Math.Min(0xFFFF, first + length)));
        }

        return ranges;
    }

    private static bool[] Model(List<CharacterRange> ranges)
    {
        var model = new bool[0x10000];
        foreach (var r in ranges)
        {
            for (var c = r.First; c <= r.Last; c++)
            {
                model[c] = true;
            }
        }

        return model;
    }

    private static List<CharacterRange> Expected(Func<int, bool> member)
    {
        var ranges = new List<CharacterRange>();
        for (var c = 0; c <= 0xFFFF; c++)
        {
            if (!member(c))
            {
                continue;
            }

            var first = c;
            while (c < 0xFFFF && member(c + 1))
            {
                c++;
            }

            ranges.Add(new(first, c));
        }

        return ranges;
    }
}
