#nullable enable
using System.Runtime.InteropServices;
using GregsEx.Contracts;
using GregsEx.Contracts.Xml;
using GregsEx.IR;

namespace GregsEx.Flavors.XmlShared;

// Generated primitive spans are immutable image data. Every admission charges the
// entire fixed data image/literal metadata conservatively, even when already warm.
// No process cache, mutable exposed arrays, culture, or ambient Unicode APIs.
internal sealed class XmlUnicodeData : IXmlUnicodeData
{
    private readonly UnicodeVersion _version;
    private XmlUnicodeData(UnicodeVersion version) => _version = version;
    public string DataId => UnicodeVersionPolicy.XmlDataId(_version);
    internal const long RetainedBytes = GeneratedXmlTables.ImageBytes + GeneratedXmlTables.LiteralBytes + 96;
    internal static long GetRetainedBytes(UnicodeVersion version) => version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedXml18Tables.ImageBytes + GeneratedXml18Tables.LiteralBytes + 96,
        UnicodeVersion.Unicode17_0 => GeneratedXml17Tables.ImageBytes + GeneratedXml17Tables.LiteralBytes + 96,
        _ => RetainedBytes
    };
    internal static bool TryCreate(ref CompileBudget budget, out XmlUnicodeData? data,
        out RegexDiagnostic diagnostic)
        => TryCreate(UnicodeVersion.Unicode16_0, ref budget, out data, out diagnostic);

    internal static bool TryCreate(UnicodeVersion version, ref CompileBudget budget, out XmlUnicodeData? data,
        out RegexDiagnostic diagnostic)
    {
        UnicodeVersionPolicy.Validate(version);
        data = null;
        var source = new SourceRange(0, 0, RegexOffsetUnit.Utf16CodeUnits);
        diagnostic = default;
        var bytes = GetRetainedBytes(version);
        if (bytes > budget.Limits.MaxPlanBytes - budget.ReservedBytes)
        {
            diagnostic = new(RegexDiagnosticCode.PlanLimitExceeded, 0, 0, source.Unit);
            return false;
        }
        if (!budget.TryCharge(1, source, out diagnostic) ||
            !budget.TryReserveBytes(bytes, source, out diagnostic))
        {
            return false;
        }

        data = new(version);
        return true;
    }
    public ReadOnlySpan<XmlInterval> Alphabet => Slice(_version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedXml18Tables.Alphabet,
        UnicodeVersion.Unicode17_0 => GeneratedXml17Tables.Alphabet,
        _ => GeneratedXmlTables.Alphabet
    });
    public ReadOnlySpan<XmlCaseMapping> CaseMappings => MemoryMarshal.Cast<int, XmlCaseMapping>(_version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedXml18Tables.CaseMappings,
        UnicodeVersion.Unicode17_0 => GeneratedXml17Tables.CaseMappings,
        _ => GeneratedXmlTables.CaseMappings
    });
    public bool TryGetCategory(ReadOnlySpan<char> name, out ReadOnlySpan<XmlInterval> intervals)
    {
        XmlSetSlice slice;
        var found = _version switch
        {
            UnicodeVersion.Unicode18_0 => GeneratedXml18Tables.Category(name, out slice),
            UnicodeVersion.Unicode17_0 => GeneratedXml17Tables.Category(name, out slice),
            _ => GeneratedXmlTables.Category(name, out slice)
        };
        intervals = found ? Slice(slice) : [];
        return found;
    }
    public bool TryGetBlock(ReadOnlySpan<char> normalizedName, out ReadOnlySpan<XmlInterval> intervals)
    {
        XmlSetSlice slice;
        var found = _version switch
        {
            UnicodeVersion.Unicode18_0 => GeneratedXml18Tables.Block(normalizedName, out slice),
            UnicodeVersion.Unicode17_0 => GeneratedXml17Tables.Block(normalizedName, out slice),
            _ => GeneratedXmlTables.Block(normalizedName, out slice)
        };
        intervals = found ? Slice(slice) : [];
        return found;
    }
    public ReadOnlySpan<XmlInterval> GetPredefined(XmlPredefinedClass kind) => Slice(_version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedXml18Tables.Predefined(kind),
        UnicodeVersion.Unicode17_0 => GeneratedXml17Tables.Predefined(kind),
        _ => GeneratedXmlTables.Predefined(kind)
    });
    private ReadOnlySpan<XmlInterval> Slice(XmlSetSlice slice) =>
        MemoryMarshal.Cast<int, XmlInterval>(_version switch
        {
            UnicodeVersion.Unicode18_0 => GeneratedXml18Tables.Intervals,
            UnicodeVersion.Unicode17_0 => GeneratedXml17Tables.Intervals,
            _ => GeneratedXmlTables.Intervals
        }).Slice(slice.Offset, slice.Count);

    internal static bool Contains(ReadOnlySpan<XmlInterval> intervals, int scalar)
    {
        int lo = 0, hi = intervals.Length - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var interval = intervals[mid];
            if (scalar < interval.First)
            {
                hi = mid - 1;
            }
            else if (scalar > interval.Last)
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
    // Missing sparse rows are identity singleton mappings. Bind CaseMappings once
    // before a matching loop; the static helper never performs virtual dispatch.
    internal static XmlCaseMapping CaseMapping(ReadOnlySpan<XmlCaseMapping> mappings, int scalar)
    {
        int lo = 0, hi = mappings.Length - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var row = mappings[mid];
            if (scalar < row.Scalar)
            {
                hi = mid - 1;
            }
            else if (scalar > row.Scalar)
            {
                lo = mid + 1;
            }
            else
            {
                return row;
            }
        }
        return new(scalar, scalar, scalar);
    }
    internal static bool CaseEquals(ReadOnlySpan<XmlCaseMapping> mappings, int left, int right)
    {
        var a = CaseMapping(mappings, left);
        var b = CaseMapping(mappings, right);
        return a.LowerKey == b.LowerKey || a.UpperKey == b.UpperKey;
    }
}
