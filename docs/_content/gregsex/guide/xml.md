---
title: XML Schema and XPath
description: XSD 1.1 Appendix G whole-value validation and W3C XPath/XQuery F&O 3.1 matching, replacement, tokenization, and string analysis.
---

GregsEx provides two distinct W3C XML regular expression profiles, both validating subjects strictly against **XML 1.0
Fifth Edition** character rules and strict UTF-16 / UTF-8 encoding (lone surrogates and illegal XML characters are
rejected rather than repaired). Both support `UnicodeVersion.Unicode16_0` (default), `UnicodeVersion.Unicode17_0`
and `UnicodeVersion.Unicode18_0`.

## XML Schema 1.1 (`XsdProfile`)

XSD 1.1 Appendix G tests **whole-value membership**, not substring search:

- `^` and `$` are ordinary literal characters.
- Parentheses group without capturing (`GroupCount == 1`).
- Character class subtraction (`[a-z-[aeiou]]`) and XML name escapes (`\i`, `\c`) are supported natively.
- Workspace searches require `startAt == 0`.

```csharp
using GregsEx;

Console.WriteLine(XsdFunctions.IsValid("bcdf", "[a-z-[aeiou]]+")); // True
Console.WriteLine(XsdFunctions.IsValid("ba", "a")); // False (whole-value only)

var pattern = RegexPattern.Parse(
    @"\i\c*",
    RegexProfiles.Xsd,
    new RegexCompileOptions(inputKind: RegexInputKind.Utf8));

using var workspace = pattern.CreateWorkspace();
ReadOnlySpan<byte> input = "item:name"u8;

if (workspace.Find(input, 0, out var range) == RegexSearchStatus.Match)
{
    Console.WriteLine(range.Length); // 9 bytes
}
```

## XPath / XQuery F&O 3.1 (`XPathProfile`)

XPath/XQuery 3.1 supports substring matching, numbered captures, backreferences, flags `s` (dot-all), `m` (multiline),
`i` (case-insensitive), `x` (ignore XML whitespace), and `q` (literal quote), plus the four standard host functions:

```csharp
using GregsEx;

Console.WriteLine(XPathFunctions.Matches("Hello", "hello", "i"));            // True
Console.WriteLine(XPathFunctions.Replace("item-42", "([0-9]+)", "[$1]"));    // item-[42]

var tokens = XPathFunctions.Tokenize(",a,", ",");                            // ["", "a", ""]
var words = XPathFunctions.Tokenize("  one\ttwo  ");                         // ["one", "two"]

var analysis = XPathFunctions.AnalyzeString("id=42", "([0-9]+)");
foreach (var node in analysis.Nodes)
{
    if (node.Kind == XPathAnalyzeNodeKind.Group)
    {
        Console.WriteLine(analysis.Input.AsSpan(node.Range.Index, node.Range.Length).ToString()); // 42
    }
}
```

- `AnalyzeString` returns an immutable typed preorder tree (`Match`, `NonMatch`, `Group`, `Text`) with parent indices
  and original UTF-16 ranges — no XML DOM required.
- Standard F&O errors throw `XPathRegexException` carrying `FORX0001` (invalid flags), `FORX0002` (invalid pattern),
  `FORX0003` (pattern matches the zero-length string in `Replace`, `Tokenize`, or `AnalyzeString`), or `FORX0004`
  (invalid replacement syntax). Resource failures remain separate (`RegexExecutionException` / `XPathHostException`).
