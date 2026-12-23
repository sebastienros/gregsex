---
title: Profiles and Unicode
description: Choose an explicit, versioned regex language profile and reproducible Unicode dataset.
---

Regular expression dialects differ substantially in syntax, anchoring, alternation precedence, capture semantics, and
character classes. In GregsEx, every pattern is parsed against an explicit `RegexProfile`. Unsupported syntax or input
representations produce structured diagnostics — GregsEx never silently switches flavors or forwards matching to another
regex engine.

## Flavor profiles

| Profile | Language & notable capabilities | Subject representation |
| --- | --- | --- |
| [`EcmaScriptProfile`](ecmascript.md) | ECMA-262 edition 16; Annex B legacy mode, `u`/`v`, `d/g/i/m/s/u/v/y`, named groups, backreferences, lookaround, Unicode properties & string sets | UTF-16 (including lone surrogates) |
| [`Pcre2Profile`](pcre2.md) | PCRE2 10.46 managed standard 8/16; recursion, subroutines, assertions, `\K`, verbs, callouts, partial matching, substitution | Raw 8-bit, UTF-8, raw 16-bit, or UTF-16 |
| [`OnigurumaProfile`](oniguruma.md) | Oniguruma 6.9.10 Ruby/TextMate syntax; atomic groups, variable lookbehind, subexpression calls, multi-pattern scanner | UTF-16 |
| [`XsdProfile`](xml.md) | XSD 1.1 Appendix G whole-value membership, XML name classes, Unicode categories/blocks, nested class subtraction | Strict XML UTF-16 or UTF-8 |
| [`XPathProfile`](xml.md) | XPath/XQuery F&O 3.1 substring matching, captures, backreferences, `s/m/i/x/q`, replace, tokenize, analyze-string | Strict XML UTF-16 or UTF-8 |
| [`PosixProfile`](posix.md) | Issue 7/2018 BRE & ERE C-byte profiles; leftmost-longest selection and POSIX submatch precedence | Bytes 1–255 (`C`/`POSIX` locale; no NUL) |
| [`RegularCoreProfile`](regular-core.md) | Experimental ordered regular subset: alternatives, classes, greedy/lazy repeats, numbered captures; no lookaround or backrefs | Strict UTF-16/UTF-8 scalars, UTF-16 units, or raw bytes |

## Shared presets (`RegexProfiles`)

Reuse shared immutable presets from `RegexProfiles` instead of repeatedly allocating common profile instances:

- `RegexProfiles.EcmaScript`, `RegexProfiles.EcmaScriptUnicode`, `RegexProfiles.EcmaScriptUnicodeSets`
- `RegexProfiles.Pcre2Utf16`, `RegexProfiles.Pcre2Utf8`, `RegexProfiles.Pcre2Raw16`, `RegexProfiles.Pcre2Raw8`
- `RegexProfiles.Oniguruma`, `RegexProfiles.OnigurumaTextMate`
- `RegexProfiles.Xsd`, `RegexProfiles.XPath`
- `RegexProfiles.PosixBasic`, `RegexProfiles.PosixExtended`
- `RegexProfiles.RegularCoreUnicodeScalars`, `RegexProfiles.RegularCoreUtf16CodeUnits`, `RegexProfiles.RegularCoreRawBytes`

Constructors remain available whenever you need custom flags, options, or Unicode datasets.

## Reproducible Unicode datasets

ECMAScript and XML profiles bundle frozen, reproducible character classification tables independent of the host OS or
.NET runtime version. Select `UnicodeVersion.Unicode16_0` (the default), `UnicodeVersion.Unicode17_0` or
`UnicodeVersion.Unicode18_0` explicitly:

```csharp
using GregsEx;

var ecma = new EcmaScriptProfile(
    EcmaScriptFlags.UnicodeSets,
    unicodeVersion: UnicodeVersion.Unicode18_0);

var letters = RegexPattern.Parse(@"\p{L}+", ecma);

var xsd = new XsdProfile(UnicodeVersion.Unicode18_0);
var xpath = new XPathProfile(XPathFlags.IgnoreCase, UnicodeVersion.Unicode18_0);
```

- `UnicodeVersion` intentionally omits a moving `Latest` member so behavior never shifts silently on upgrade.
- The active dataset is reflected in `profile.DataId` (for example, `Unicode-18.0.0+Emoji-18.0` or
  `Unicode-18.0.0+XML-1.0-5e`).
- PCRE2 10.46 and Oniguruma 6.9.10 retain their own upstream Unicode 16.0 tables pinned to their source revisions.
- Source-generated patterns select the same dataset via
  `[GeneratedPattern(pattern, EcmaScriptFlags.UnicodeSets, UnicodeVersion = UnicodeVersion.Unicode18_0)]`.
