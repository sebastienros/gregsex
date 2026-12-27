using GregsEx.Flavors.Oniguruma;
using Xunit;

namespace GregsEx.Tests.Flavors.Oniguruma;

// A set builder keeps the ranges it gets in order and sorts only the others: whatever the order, the set has the members
// that were added, as sorted, merged ranges.
public sealed class CharSetTests
{
    [Fact]
    public void RangesAddedInAnyOrderGiveTheirUnionSortedAndMerged()
    {
        var random = new Random(20261227);
        for (var round = 0; round < 2_000; round++)
        {
            var builder = new OnigCharSet.Builder();
            var members = new bool[200];
            for (var i = random.Next(12); i > 0; i--)
            {
                var first = random.Next(members.Length);
                var last = Math.Min(members.Length - 1, first + random.Next(-2, 12));
                switch (random.Next(3))
                {
                    case 0:
                        last = first;
                        builder.Add(first);
                        break;
                    case 1:
                        builder.Add(first, last);
                        break;
                    default:
                        var set = new OnigCharSet.Builder();
                        set.Add(first, last);
                        set.Add(first / 2);
                        members[first / 2] = true;
                        builder.Add(set.Build());
                        break;
                }

                for (var c = first; c <= last; c++)
                {
                    members[c] = true;
                }
            }

            var expected = new List<int>();
            for (var c = 0; c < members.Length; c++)
            {
                if (members[c] && (c == 0 || !members[c - 1]))
                {
                    expected.Add(c);
                }

                if (members[c] && (c == members.Length - 1 || !members[c + 1]))
                {
                    expected.Add(c);
                }
            }

            Assert.Equal(expected.Count == 0, builder.IsEmpty);
            Assert.Equal(expected, builder.Build().Ranges);
        }
    }

    [Fact]
    public void ASetIsCaseClosedOnce()
    {
        var builder = new OnigCharSet.Builder();
        builder.Add('k');
        builder.Add('a', 'c');
        var set = builder.Build();

        var closed = OnigUnicode.CaseClose(set);

        // K, k and the Kelvin sign.
        Assert.Equal(['A', 'C', 'K', 'K', 'a', 'c', 'k', 'k', 0x212A, 0x212A], closed.Ranges);
        Assert.Same(closed, OnigUnicode.CaseClose(set));
        Assert.Same(closed, OnigUnicode.CaseClose(closed));
    }
}
