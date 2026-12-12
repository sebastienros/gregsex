---
title: RegularCore
description: Experimental bounded regular subset with ordered alternation, character classes, greedy and lazy quantifiers, and numbered captures.
---

`RegularCoreProfile` (`RegularCore-1-experimental`) is GregsEx's minimal, linear-time-oriented regular subset powered
by a bounded Thompson NFA executor and optional lowered kernels. It makes no compatibility claim for any external regex
language.

## Supported constructs

- Literals, `.` (excludes LF unless `RegularCoreFlags.DotAll` is set), and character classes `[...]` / `[^...]`
- Concatenation and ordered alternation `a|b`
- Greedy and lazy quantifiers (`*`, `+`, `?`, `{n}`, `{n,}`, `{n,m}` and `*?`, `+?`, `??`, `{n,m}?`)
- Numbered capturing groups `(...)` and non-capturing groups `(?:...)`
- Anchors `^` and `$`

Lookaround assertions and backreferences are intentionally rejected with structured `UnsupportedFeature` diagnostics.

## Text alphabet modes

| `RegularCoreMode` | Admitted `RegexInputKind` | Preset |
| --- | --- | --- |
| `UnicodeScalars` | `Utf16` or `Utf8` (strict scalar validation) | `RegexProfiles.RegularCoreUnicodeScalars` |
| `Utf16CodeUnits` | `Utf16` (individual 16-bit code units including lone surrogates) | `RegexProfiles.RegularCoreUtf16CodeUnits` |
| `RawBytes` | `Bytes` (0–255 uninterpreted bytes) | `RegexProfiles.RegularCoreRawBytes` |

```csharp
using GregsEx;

var pattern = RegexPattern.Parse(
    "((a)|b)+c",
    RegexProfiles.RegularCoreUnicodeScalars,
    new RegexCompileOptions(inputKind: RegexInputKind.Utf8));

using var workspace = pattern.CreateWorkspace();
var status = workspace.Find("bbaaac"u8, 0, out var range);
Console.WriteLine($"{status}: [{range.Index}..{range.Index + range.Length}]"); // Match: [0..6]
```
