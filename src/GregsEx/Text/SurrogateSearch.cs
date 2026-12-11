#nullable enable
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GregsEx.Text;

// The first UTF-16 surrogate in a span, or -1. On .NET, ReadOnlySpan<char>.IndexOfAnyInRange allocates on every call
// (about 20 bytes once optimized, about 100 before tier-up); the same vectorized search over ushort allocates nothing.
internal static class SurrogateSearch
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfAny(ReadOnlySpan<char> span)
#if NET8_0_OR_GREATER
        => MemoryMarshal.Cast<char, ushort>(span).IndexOfAnyInRange((ushort)0xD800, (ushort)0xDFFF);
#else
        => span.IndexOfAnyInRange('\uD800', '\uDFFF');
#endif
}
