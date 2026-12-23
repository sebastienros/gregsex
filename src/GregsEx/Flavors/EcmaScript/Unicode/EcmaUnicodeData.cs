#nullable enable
using System.Runtime.InteropServices;
using GregsEx.Contracts;
using GregsEx.Contracts.EcmaScript;
using GregsEx.IR;

namespace GregsEx.Flavors.EcmaScript.Unicode;

// The process-wide immutable data is admitted once, before any managed table copy.
// Static primitive spans are image data. Their exact size plus a conservative
// bound for literal metadata is disclosed and charged in the cold admission.
// Subsequent factories charge only their 32-byte table reference, not a hidden copy.
internal sealed class EcmaUnicodeData : IEcmaUnicodeData
{
    private static readonly Lock Gate = new();
    private static EcmaUnicodeData? _shared;
    private static EcmaUnicodeData? _shared17;
    private static EcmaUnicodeData? _shared18;
    private readonly UnicodeVersion _version;
    public string DataId => UnicodeVersionPolicy.EcmaDataId(_version);
    public EcmaCaseTables CaseTables { get; }
    internal long RetainedBytes => ImageBytes(_version) + CaseTables.RetainedBytes + 64;
    internal const long ReferenceBytes = 32;
    private EcmaUnicodeData(EcmaCaseTables tables, UnicodeVersion version)
    { CaseTables = tables; _version = version; }

    internal static bool TryCreate(ref CompileBudget budget, out EcmaUnicodeData? data,
        out RegexDiagnostic diagnostic)
        => TryCreate(UnicodeVersion.Unicode16_0, ref budget, out data, out diagnostic);

    internal static bool TryCreate(UnicodeVersion version, ref CompileBudget budget, out EcmaUnicodeData? data,
        out RegexDiagnostic diagnostic)
    {
        UnicodeVersionPolicy.Validate(version);
        data = null;
        diagnostic = default;
        var source = new SourceRange(0, 0, RegexOffsetUnit.Utf16CodeUnits);
        lock (Gate)
        {
            ref var shared = ref Shared(version);
            var fold = UnicodeFold(version);
            var upper = LegacyUppercase(version);
            var bytes = ReferenceBytes;
            if (shared is null)
            {
                bytes += ImageBytes(version) + 64 + 128 + 4L * (fold.Length + upper.Length);
            }

            if (bytes > budget.Limits.MaxPlanBytes)
            {
                diagnostic = new(RegexDiagnosticCode.PlanLimitExceeded, 0, 0, source.Unit);
                return false;
            }
            if (!budget.TryCharge(1, source, out diagnostic) ||
                !budget.TryReserveBytes(ReferenceBytes, source, out diagnostic))
            {
                return false;
            }

            if (shared is null)
            {
                var imageBytes = ImageBytes(version) + 64;
                if (!budget.TryReserveBytes(imageBytes, source, out diagnostic) ||
                    !EcmaCaseTables.TryCreate(
                        MemoryMarshal.Cast<int, EcmaCaseMapping>(fold),
                        MemoryMarshal.Cast<int, EcmaCaseMapping>(upper),
                        ref budget, out var tables, out diagnostic))
                {
                    return false;
                }

                shared = new(tables!, version);
            }
            data = shared;
            return true;
        }
    }

    public bool TryResolveProperty(ReadOnlySpan<char> name, ReadOnlySpan<char> value,
        bool unicodeSets, out EcmaProperty property)
    {
        property = default;
        string? canonical;
        EcmaPropertyKind kind;
        if (!value.IsEmpty)
        {
            if (name.SequenceEqual("General_Category") || name.SequenceEqual("gc"))
            { kind = EcmaPropertyKind.GeneralCategory; canonical = CategoryAlias(value); }
            else if (name.SequenceEqual("Script") || name.SequenceEqual("sc"))
            { kind = EcmaPropertyKind.Script; canonical = ScriptAlias(value); }
            else if (name.SequenceEqual("Script_Extensions") || name.SequenceEqual("scx"))
            { kind = EcmaPropertyKind.ScriptExtensions; canonical = ScriptAlias(value); }
            else
            {
                return false;
            }
        }
        else
        {
            kind = EcmaPropertyKind.GeneralCategory;
            canonical = CategoryAlias(name);
            if (canonical is null)
            { kind = EcmaPropertyKind.Binary; canonical = BinaryAlias(name); }
            if (canonical is null && unicodeSets)
            { kind = EcmaPropertyKind.String; canonical = StringAlias(name); }
        }
        if (canonical is null)
        {
            return false;
        }

        property = new(kind, canonical);
        return true;
    }

    public ReadOnlySpan<EcmaInterval> GetIntervals(EcmaProperty property)
    {
        var (offset, count) = IntervalSlice(property);
        return MemoryMarshal.Cast<int, EcmaInterval>(Intervals).Slice(offset, count);
    }

    public ReadOnlySpan<EcmaStringSlice> GetStrings(EcmaProperty property)
    {
        if (property.Kind != EcmaPropertyKind.String)
        { _ = IntervalSlice(property); return []; }
        var (offset, count) = StringSlice(property.CanonicalName);
        return MemoryMarshal.Cast<int, EcmaStringSlice>(StringSlices).Slice(offset, count);
    }

    public ReadOnlySpan<int> GetStringCodePoints(EcmaProperty property)
    {
        _ = IntervalSlice(property);
        // String slices use global offsets; consumers always access only their slices.
        return property.Kind == EcmaPropertyKind.String ? StringCodePoints : [];
    }

    public bool IsIdentifierStart(int codePoint) => codePoint is '$' or '_' ||
        Contains(GetIntervals(new(EcmaPropertyKind.Binary, "ID_Start")), codePoint);
    public bool IsIdentifierContinue(int codePoint) => codePoint is '$' or '_' or 0x200c or 0x200d ||
        Contains(GetIntervals(new(EcmaPropertyKind.Binary, "ID_Continue")), codePoint);

    private static bool Contains(ReadOnlySpan<EcmaInterval> intervals, int value)
    {
        if ((uint)value > 0x10ffff)
        {
            return false;
        }

        int lo = 0, hi = intervals.Length - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var interval = intervals[mid];
            if (value < interval.First)
            {
                hi = mid - 1;
            }
            else if (value > interval.Last)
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

    // Every choice between the generated tables is below; Validate has refused other versions before one is made.
    private static ref EcmaUnicodeData? Shared(UnicodeVersion version)
    {
        switch (version)
        {
            case UnicodeVersion.Unicode18_0: return ref _shared18;
            case UnicodeVersion.Unicode17_0: return ref _shared17;
            default: return ref _shared;
        }
    }

    private static long ImageBytes(UnicodeVersion version) => version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.StaticImageBytes + GeneratedUnicode18Tables.LiteralBytes,
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.StaticImageBytes + GeneratedUnicode17Tables.LiteralBytes,
        _ => GeneratedUnicodeTables.StaticImageBytes + GeneratedUnicodeTables.LiteralBytes
    };

    private static ReadOnlySpan<int> UnicodeFold(UnicodeVersion version) => version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.UnicodeFold,
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.UnicodeFold,
        _ => GeneratedUnicodeTables.UnicodeFold
    };

    private static ReadOnlySpan<int> LegacyUppercase(UnicodeVersion version) => version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.LegacyUppercase,
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.LegacyUppercase,
        _ => GeneratedUnicodeTables.LegacyUppercase
    };

    private ReadOnlySpan<int> Intervals => _version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.Intervals,
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.Intervals,
        _ => GeneratedUnicodeTables.Intervals
    };

    private ReadOnlySpan<int> StringSlices => _version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.StringSlices,
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.StringSlices,
        _ => GeneratedUnicodeTables.StringSlices
    };

    private ReadOnlySpan<int> StringCodePoints => _version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.StringCodePoints,
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.StringCodePoints,
        _ => GeneratedUnicodeTables.StringCodePoints
    };

    private (int Offset, int Count) IntervalSlice(EcmaProperty property) => _version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.IntervalSlice(property),
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.IntervalSlice(property),
        _ => GeneratedUnicodeTables.IntervalSlice(property)
    };

    private (int Offset, int Count) StringSlice(string name) => _version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.StringSlice(name),
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.StringSlice(name),
        _ => GeneratedUnicodeTables.StringSlice(name)
    };

    private string? CategoryAlias(ReadOnlySpan<char> name) => _version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.CategoryAlias(name),
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.CategoryAlias(name),
        _ => GeneratedUnicodeTables.CategoryAlias(name)
    };

    private string? ScriptAlias(ReadOnlySpan<char> name) => _version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.ScriptAlias(name),
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.ScriptAlias(name),
        _ => GeneratedUnicodeTables.ScriptAlias(name)
    };

    private string? BinaryAlias(ReadOnlySpan<char> name) => _version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.BinaryAlias(name),
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.BinaryAlias(name),
        _ => GeneratedUnicodeTables.BinaryAlias(name)
    };

    private string? StringAlias(ReadOnlySpan<char> name) => _version switch
    {
        UnicodeVersion.Unicode18_0 => GeneratedUnicode18Tables.StringAlias(name),
        UnicodeVersion.Unicode17_0 => GeneratedUnicode17Tables.StringAlias(name),
        _ => GeneratedUnicodeTables.StringAlias(name)
    };
}
