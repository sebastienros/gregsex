---
title: Oniguruma 6.9.10
description: Ruby and TextMate grammar regular expressions with atomic groups, variable-length lookbehind, subexpression calls, and multi-pattern scanning.
---

`OnigurumaProfile` implements **Oniguruma 6.9.10** with `ONIG_SYNTAX_ONIGURUMA` (Ruby syntax) over UTF-16 subjects and
Oniguruma's own Unicode 16.0 property and case-fold tables. It is designed to power TextMate grammar engines such as
[Tint](https://github.com/sebastienros/tint) cleanly under JIT, trimming, and NativeAOT.

## Parsing and matching

```csharp
using GregsEx;

var pattern = OnigurumaPattern.Parse(
    @"(?<=\b(?:fn|let|mut)\s+)(?<ident>[a-zA-Z_]\w*)",
    RegexProfiles.OnigurumaTextMate);

var workspace = pattern.CreateWorkspace();
Span<RegexCapture> groups = stackalloc RegexCapture[pattern.GroupCount];
ReadOnlySpan<char> line = "let mut cursor = 0;";

if (workspace.FindCaptures(line, 0, groups, out var range) == RegexSearchStatus.Match)
{
    Console.WriteLine(line.Slice(range.Index, range.Length).ToString()); // cursor
}
```

## Compile options

| `OnigurumaOptions` | Effect |
| --- | --- |
| `IgnoreCase` | Simple Unicode case folding (`(?i)`) |
| `Multiline` | `.` also matches newlines (`(?m)` in Ruby/Oniguruma) |
| `Extended` | Ignore unescaped whitespace and `#` comments (`(?x)`) |
| `CaptureGroup` | Unnamed groups still capture when named groups exist (TextMate default, `RegexProfiles.OnigurumaTextMate`) |
| `DontCaptureGroup` | Only named groups capture (mutually exclusive with `CaptureGroup`) |

For large TextMate grammar rules with thousands of alternations or groups, pass `OnigurumaCompileOptions.TextMate`,
which raises compile ceilings consistently across runtime parsing and source generation.

## Multi-pattern TextMate scanner (`OnigurumaScanner`)

TextMate tokenizers evaluate dozens of rules against every line and pick the earliest match. `OnigurumaScanner` shares
line state across rules, tracks cached match positions per line version, and advances through a line without re-running
rules that cannot match earlier than the current cursor.
