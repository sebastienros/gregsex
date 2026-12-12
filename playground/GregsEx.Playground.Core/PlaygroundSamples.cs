namespace GregsEx.Playground;

/// <summary>One built-in example shown in the playground sample selector.</summary>
public sealed record PlaygroundSample(string Id, string Title, string Description, PlaygroundState State);

/// <summary>Curated examples spanning every GregsEx profile plus .NET Regex.</summary>
public static class PlaygroundSamples
{
    public static PlaygroundSample Default => All[0];

    public static IReadOnlyList<PlaygroundSample> All { get; } =
    [
        new(
            "ecma-dates",
            "ECMAScript: Named groups & dates",
            "ECMA-262 edition 16 named captures, global iteration, and named replacement.",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.EcmaScript,
                Pattern = @"(?<year>\d{4})-(?<month>\d{2})-(?<day>\d{2})",
                Input = "Releases:\n2026-04-15 v0.1.0\n2026-10-16 v0.2.0\nInvalid: 2026-4-1",
                Replacement = "$<day>/$<month>/$<year>",
                Options = new PlaygroundOptions { EcmaGlobal = true, EcmaUnicode = true, EcmaHasIndices = true },
            }),

        new(
            "ecma-v-sets",
            "ECMAScript: Unicode sets (v flag)",
            "Set subtraction with the ES2024/2025 v flag: Greek letters excluding alpha and omega.",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.EcmaScript,
                Pattern = @"[\p{Script=Greek}--[αωΑΩ]]+",
                Input = "Greek words: αβγδ, λμνξ, Ωμέγα, Hello 123",
                Replacement = "[$&]",
                Options = new PlaygroundOptions { EcmaGlobal = true, EcmaUnicode = false, EcmaUnicodeSets = true },
            }),

        new(
            "pcre2-recursion",
            "PCRE2: Balanced parentheses (recursion)",
            "Recursive pattern (?R) with possessive quantifiers matching nested parentheses.",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.Pcre2,
                Pattern = @"\((?:[^()]++|(?R))*+\)",
                Input = "expr = f(a, g(b, h(c))) + (x * (y + 1))",
                Replacement = "[EXPR]",
                Options = new PlaygroundOptions { Pcre2Utf = true },
            }),

        new(
            "pcre2-mark-bsk",
            "PCRE2: Reset start (\\K) & (*MARK)",
            "Uses \\K to keep only the value and (*MARK:name) to tag which branch matched.",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.Pcre2,
                Pattern = @"\b\w+=\K(?:\d+(*MARK:number)|[a-z]+(*MARK:ident))",
                Input = "host=localhost port=8080 retries=3 mode=strict",
                Replacement = "<$0>",
                Options = new PlaygroundOptions { Pcre2Utf = true },
            }),

        new(
            "onig-textmate",
            "Oniguruma: TextMate grammar rule",
            "Oniguruma 6.9.10 Ruby/TextMate syntax with named groups and variable lookbehind.",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.Oniguruma,
                Pattern = @"(?<=\b(?:fn|let|mut)\s+)(?<ident>[a-zA-Z_]\w*)",
                Input = "fn parse_pattern(src: &str) {\n    let mut cursor = 0;\n    let limit = 1024;\n}",
                Options = new PlaygroundOptions { OnigCaptureGroup = true },
            }),

        new(
            "xsd-subtraction",
            "XSD 1.1: Whole-value class subtraction",
            "XSD 1.1 Appendix G matches the entire lexical value; [a-z-[aeiou]]+ matches consonants only.",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.Xsd,
                Pattern = @"[a-z-[aeiou]]+",
                Input = "bcdfgh",
                Options = new PlaygroundOptions(),
            }),

        new(
            "xpath-analyze",
            "XPath / XQuery 3.1: Replace & analyze",
            "F&O 3.1 matching, replacement, tokenization, and AnalyzeString tree.",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.XPath,
                Pattern = @"([a-z]+)=([0-9]+)",
                Input = "width=640, height=480, depth=32",
                Replacement = "[$1:$2]",
                Options = new PlaygroundOptions(),
            }),

        new(
            "posix-ere",
            "POSIX ERE: Leftmost-longest selection",
            "Unlike ordered alternation, POSIX picks the longest whole match (aa, not a).",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.PosixExtended,
                Pattern = @"(a|aa)(a?)",
                Input = "aa",
                Options = new PlaygroundOptions(),
            }),

        new(
            "posix-bre",
            "POSIX BRE: Escaped groups & backreference",
            "POSIX Basic Regular Expressions require \\( \\) for groups and support \\1..\\9.",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.PosixBasic,
                Pattern = @"\([a-z]\{2,\}\) \1",
                Input = "the quick brown fox fox jumped over over the lazy dog",
                Options = new PlaygroundOptions(),
            }),

        new(
            "regular-core",
            "RegularCore: Ordered regular subset",
            "Bounded Thompson NFA matching over the experimental RegularCore v1 subset.",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.RegularCore,
                Pattern = @"((a)|b)+c",
                Input = "zz bbaaac and abbc!",
                Options = new PlaygroundOptions(),
            }),

        new(
            "dotnet-balancing",
            ".NET Regex: Balancing groups",
            "System.Text.RegularExpressions balancing groups for nested brackets.",
            new PlaygroundState
            {
                Profile = PlaygroundProfile.DotNet,
                Pattern = @"\[(?:[^\[\]]|(?<open>\[)|(?<-open>\]))*(?(open)(?!))\]",
                Input = "items: [a, [b, [c]], d] and [x, y]",
                Replacement = "($0)",
                Options = new PlaygroundOptions(),
            }),
    ];
}
