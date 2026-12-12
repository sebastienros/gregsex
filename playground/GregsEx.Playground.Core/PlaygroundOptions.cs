namespace GregsEx.Playground;

/// <summary>The regex profile executed in the playground.</summary>
public enum PlaygroundProfile
{
    /// <summary>ECMAScript 2025 (ECMA-262 edition 16).</summary>
    EcmaScript,

    /// <summary>PCRE2 10.46 managed standard matcher (UTF-16 or UTF-8).</summary>
    Pcre2,

    /// <summary>Oniguruma 6.9.10 Ruby/TextMate syntax.</summary>
    Oniguruma,

    /// <summary>XML Schema 1.1 Appendix G whole-value membership.</summary>
    Xsd,

    /// <summary>XPath / XQuery F&amp;O 3.1 regular expressions.</summary>
    XPath,

    /// <summary>POSIX Issue 7/2018 Extended Regular Expressions (ERE, C-byte).</summary>
    PosixExtended,

    /// <summary>POSIX Issue 7/2018 Basic Regular Expressions (BRE, C-byte).</summary>
    PosixBasic,

    /// <summary>Experimental RegularCore v1 ordered regular subset.</summary>
    RegularCore,

    /// <summary>.NET System.Text.RegularExpressions.Regex.</summary>
    DotNet,
}

/// <summary>The output tab shown in the playground.</summary>
public enum PlaygroundView
{
    /// <summary>Matches, captures, and inline highlighting.</summary>
    Matches,

    /// <summary>Replacement output.</summary>
    Replace,

    /// <summary>Split / tokenize / analyze output.</summary>
    Split,

    /// <summary>Profile metadata, group table, and execution details.</summary>
    Details,
}

/// <summary>Metadata for a selectable playground profile.</summary>
public sealed record PlaygroundProfileInfo(
    PlaygroundProfile Profile,
    string Label,
    string ShortLabel,
    string Summary,
    bool SupportsReplace,
    bool SupportsSplit,
    bool IsGregsEx);

/// <summary>Profile-specific flags and execution bounds.</summary>
public sealed record PlaygroundOptions
{
    // Shared execution options
    public bool FindAll { get; init; } = true;
    public RegexExecutionMode ExecutionMode { get; init; } = RegexExecutionMode.Auto;
    public UnicodeVersion UnicodeVersion { get; init; } = UnicodeVersion.Unicode16_0;
    public int MaxMatches { get; init; } = 500;
    public long MaxWork { get; init; } = 1_000_000;

    // ECMAScript flags (defaults: g + u)
    public bool EcmaGlobal { get; init; } = true;
    public bool EcmaIgnoreCase { get; init; }
    public bool EcmaMultiline { get; init; }
    public bool EcmaDotAll { get; init; }
    public bool EcmaUnicode { get; init; } = true;
    public bool EcmaUnicodeSets { get; init; }
    public bool EcmaSticky { get; init; }
    public bool EcmaHasIndices { get; init; }

    // PCRE2 flags (default: UTF-16 + UTF)
    public bool Pcre2Utf8 { get; init; }
    public bool Pcre2Utf { get; init; } = true;
    public bool Pcre2Ucp { get; init; }
    public bool Pcre2Caseless { get; init; }
    public bool Pcre2Multiline { get; init; }
    public bool Pcre2DotAll { get; init; }
    public bool Pcre2Extended { get; init; }
    public bool Pcre2ExtendedMore { get; init; }
    public bool Pcre2Ungreedy { get; init; }
    public bool Pcre2DupNames { get; init; }
    public bool Pcre2Anchored { get; init; }
    public bool Pcre2EndAnchored { get; init; }
    public bool Pcre2NoAutoCapture { get; init; }
    public bool Pcre2PartialSoft { get; init; }
    public bool Pcre2PartialHard { get; init; }

    // Oniguruma flags (default: CaptureGroup like TextMate)
    public bool OnigIgnoreCase { get; init; }
    public bool OnigMultiline { get; init; }
    public bool OnigExtended { get; init; }
    public bool OnigCaptureGroup { get; init; } = true;
    public bool OnigDontCaptureGroup { get; init; }

    // XSD flags
    public bool XsdUtf8 { get; init; }

    // XPath flags
    public bool XPathDotAll { get; init; }
    public bool XPathMultiline { get; init; }
    public bool XPathIgnoreCase { get; init; }
    public bool XPathIgnoreWhitespace { get; init; }
    public bool XPathQuote { get; init; }

    // POSIX flags
    public bool PosixIgnoreCase { get; init; }
    public bool PosixNewline { get; init; }
    public bool PosixNoSub { get; init; }
    public bool PosixNotBol { get; init; }
    public bool PosixNotEol { get; init; }

    // RegularCore flags
    public RegularCoreMode RegularCoreMode { get; init; } = RegularCoreMode.UnicodeScalars;
    public bool RegularCoreDotAll { get; init; }
    public bool RegularCoreUtf8 { get; init; }

    // .NET System.Text.RegularExpressions options
    public bool DotNetIgnoreCase { get; init; }
    public bool DotNetMultiline { get; init; }
    public bool DotNetSingleline { get; init; }
    public bool DotNetIgnorePatternWhitespace { get; init; }
    public bool DotNetExplicitCapture { get; init; }
    public bool DotNetRightToLeft { get; init; }
    public bool DotNetCultureInvariant { get; init; }
    public bool DotNetEcmaScript { get; init; }
    public bool DotNetNonBacktracking { get; init; }

    /// <summary>Catalog of all profiles in display order.</summary>
    public static IReadOnlyList<PlaygroundProfileInfo> Profiles { get; } =
    [
        new(PlaygroundProfile.EcmaScript, "ECMAScript 2025", "ECMAScript", "ECMA-262 edition 16 (UTF-16, Annex B / u / v)", SupportsReplace: true, SupportsSplit: true, IsGregsEx: true),
        new(PlaygroundProfile.Pcre2, "PCRE2 10.46", "PCRE2", "Managed PCRE2 standard matcher (recursion, \\K, (*MARK), partial)", SupportsReplace: true, SupportsSplit: false, IsGregsEx: true),
        new(PlaygroundProfile.Oniguruma, "Oniguruma 6.9.10", "Oniguruma", "Ruby / TextMate syntax (atomic groups, lookbehind, subexpression calls)", SupportsReplace: false, SupportsSplit: false, IsGregsEx: true),
        new(PlaygroundProfile.Xsd, "XSD 1.1", "XSD", "XML Schema 1.1 Appendix G whole-value membership (class subtraction)", SupportsReplace: false, SupportsSplit: false, IsGregsEx: true),
        new(PlaygroundProfile.XPath, "XPath / XQuery 3.1", "XPath", "W3C F&O 3.1 substring matching, replace, tokenize, analyze-string", SupportsReplace: true, SupportsSplit: true, IsGregsEx: true),
        new(PlaygroundProfile.PosixExtended, "POSIX ERE", "POSIX ERE", "Issue 7/2018 Extended Regular Expressions (leftmost-longest, C-byte)", SupportsReplace: false, SupportsSplit: false, IsGregsEx: true),
        new(PlaygroundProfile.PosixBasic, "POSIX BRE", "POSIX BRE", "Issue 7/2018 Basic Regular Expressions (escaped groups, backrefs, C-byte)", SupportsReplace: false, SupportsSplit: false, IsGregsEx: true),
        new(PlaygroundProfile.RegularCore, "RegularCore", "RegularCore", "Experimental ordered regular subset (Thompson NFA)", SupportsReplace: false, SupportsSplit: false, IsGregsEx: true),
        new(PlaygroundProfile.DotNet, ".NET (BCL Regex)", ".NET", "System.Text.RegularExpressions.Regex for side-by-side comparison", SupportsReplace: true, SupportsSplit: true, IsGregsEx: false),
    ];

    public static PlaygroundProfileInfo GetProfileInfo(PlaygroundProfile profile) =>
        Profiles.FirstOrDefault(p => p.Profile == profile) ?? Profiles[0];

    public string FormatActiveFlags(PlaygroundProfile profile) => profile switch
    {
        PlaygroundProfile.EcmaScript => FormatEcmaFlags(),
        PlaygroundProfile.Pcre2 => FormatPcre2Flags(),
        PlaygroundProfile.Oniguruma => FormatOnigFlags(),
        PlaygroundProfile.Xsd => XsdUtf8 ? "utf8" : "utf16",
        PlaygroundProfile.XPath => FormatXPathFlags(),
        PlaygroundProfile.PosixExtended or PlaygroundProfile.PosixBasic => FormatPosixFlags(),
        PlaygroundProfile.RegularCore => RegularCoreDotAll ? "s" : "",
        PlaygroundProfile.DotNet => FormatDotNetFlags(),
        _ => "",
    };

    private string FormatEcmaFlags()
    {
        Span<char> chars = stackalloc char[8];
        var len = 0;
        if (EcmaHasIndices)
        { chars[len++] = 'd'; }
        if (EcmaGlobal)
        { chars[len++] = 'g'; }
        if (EcmaIgnoreCase)
        { chars[len++] = 'i'; }
        if (EcmaMultiline)
        { chars[len++] = 'm'; }
        if (EcmaDotAll)
        { chars[len++] = 's'; }
        if (EcmaUnicodeSets)
        { chars[len++] = 'v'; }
        else if (EcmaUnicode)
        { chars[len++] = 'u'; }
        if (EcmaSticky)
        { chars[len++] = 'y'; }
        return new string(chars[..len]);
    }

    private string FormatPcre2Flags()
    {
        var parts = new List<string>(8);
        if (Pcre2Caseless)
        { parts.Add("i"); }
        if (Pcre2Multiline)
        { parts.Add("m"); }
        if (Pcre2DotAll)
        { parts.Add("s"); }
        if (Pcre2ExtendedMore)
        { parts.Add("xx"); }
        else if (Pcre2Extended)
        { parts.Add("x"); }
        if (Pcre2Ungreedy)
        { parts.Add("U"); }
        if (Pcre2DupNames)
        { parts.Add("J"); }
        if (Pcre2NoAutoCapture)
        { parts.Add("n"); }
        if (Pcre2Ucp)
        { parts.Add("ucp"); }
        if (Pcre2Utf8)
        { parts.Add("utf8"); }
        if (Pcre2PartialHard)
        { parts.Add("partial-hard"); }
        else if (Pcre2PartialSoft)
        { parts.Add("partial-soft"); }
        return string.Join(" ", parts);
    }

    private string FormatOnigFlags()
    {
        Span<char> chars = stackalloc char[3];
        var len = 0;
        if (OnigIgnoreCase)
        { chars[len++] = 'i'; }
        if (OnigMultiline)
        { chars[len++] = 'm'; }
        if (OnigExtended)
        { chars[len++] = 'x'; }
        return new string(chars[..len]);
    }

    public string FormatXPathFlags()
    {
        Span<char> chars = stackalloc char[5];
        var len = 0;
        if (XPathDotAll)
        { chars[len++] = 's'; }
        if (XPathMultiline)
        { chars[len++] = 'm'; }
        if (XPathIgnoreCase)
        { chars[len++] = 'i'; }
        if (XPathIgnoreWhitespace)
        { chars[len++] = 'x'; }
        if (XPathQuote)
        { chars[len++] = 'q'; }
        return new string(chars[..len]);
    }

    private string FormatPosixFlags()
    {
        var parts = new List<string>(4);
        if (PosixIgnoreCase)
        { parts.Add("ICASE"); }
        if (PosixNewline)
        { parts.Add("NEWLINE"); }
        if (PosixNoSub)
        { parts.Add("NOSUB"); }
        if (PosixNotBol)
        { parts.Add("NOTBOL"); }
        if (PosixNotEol)
        { parts.Add("NOTEOL"); }
        return string.Join(" ", parts);
    }

    private string FormatDotNetFlags()
    {
        var parts = new List<string>(6);
        if (DotNetIgnoreCase)
        { parts.Add("i"); }
        if (DotNetMultiline)
        { parts.Add("m"); }
        if (DotNetSingleline)
        { parts.Add("s"); }
        if (DotNetIgnorePatternWhitespace)
        { parts.Add("x"); }
        if (DotNetExplicitCapture)
        { parts.Add("n"); }
        if (DotNetRightToLeft)
        { parts.Add("rtl"); }
        if (DotNetCultureInvariant)
        { parts.Add("inv"); }
        if (DotNetEcmaScript)
        { parts.Add("ecma"); }
        if (DotNetNonBacktracking)
        { parts.Add("nonbacktracking"); }
        return string.Join(" ", parts);
    }
}
