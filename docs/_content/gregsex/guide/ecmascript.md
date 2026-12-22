---
title: ECMAScript 2025
description: ECMA-262 edition 16 regular expressions with Annex B legacy mode, u and v Unicode sets, stateful LastIndex matching, replacement, and splitting.
---

`EcmaScriptProfile` implements **ECMA-262 edition 16 (ECMAScript 2025)** over UTF-16 strings (including lone surrogates),
independent of .NET's `RegexOptions.ECMAScript`.

## Flags and modes

| Flag | `EcmaScriptFlags` | Meaning |
| --- | --- | --- |
| `d` | `HasIndices` | Expose match & group index ranges on `EcmaScriptExecResult` |
| `g` | `Global` | Stateful global iteration with `LastIndex` |
| `i` | `IgnoreCase` | ECMAScript case folding (ASCII/legacy or Unicode Simple Case Folding with `u`/`v`) |
| `m` | `Multiline` | `^` and `$` match around ECMAScript line terminators (`\n`, `\r`, `\u2028`, `\u2029`) |
| `s` | `DotAll` | `.` also matches line terminators |
| `u` | `Unicode` | Code-point matching, strict syntax, `\p{...}` properties |
| `v` | `UnicodeSets` | Set subtraction (`--`), intersection (`&&`), nested classes, properties of strings (mutually exclusive with `u`) |
| `y` | `Sticky` | Anchor matches at `LastIndex` |

Without `u` or `v`, ECMAScript runs in **Annex B legacy mode** (`profile.UsesAnnexB == true`), accepting web-compatible
identity escapes and legacy grammar rules.

Use `EcmaScriptProfile.TryParseFlags` to validate a raw JS flag string with exact flag-offset diagnostics:

```csharp
if (EcmaScriptProfile.TryParseFlags("giv", out var profile, out var diagnostic, UnicodeVersion.Unicode17_0))
{
    var pattern = RegexPattern.Parse(@"[\p{Script=Greek}--[αω]]+", profile!);
}
```

## Proposals

Syntax that is not in edition 16 is off unless the profile selects it. `EcmaScriptProposals.BufferBoundaries` adds the
[buffer boundaries](https://github.com/tc39/proposal-regexp-buffer-boundaries) `\A` (start of the input), `\z` (end of the
input) and `\Z` (end of the input, or before one final line terminator) under `u` and `v`, whatever the `m` flag says:

```csharp
var profile = new EcmaScriptProfile(
    EcmaScriptFlags.Unicode | EcmaScriptFlags.Multiline,
    UnicodeVersion.Unicode17_0,
    EcmaScriptProposals.BufferBoundaries);
var pattern = RegexPattern.Parse(@"\A#.*$", profile);
```

## Stateful host operations (`EcmaScriptMatcher`)

Bind an ECMAScript `RegexPattern` to an `EcmaScriptMatcher` for JavaScript host operations (`Exec`, `ExecNext`, `Test`,
`Match`, `MatchAll`, `Search`, `Replace`, `ReplaceAll`, and `Split`) with private numeric `LastIndex` state:

```csharp
using GregsEx;

var profile = new EcmaScriptProfile(EcmaScriptFlags.Global | EcmaScriptFlags.Unicode);
var pattern = RegexPattern.Parse(@"(?<word>[a-z]+)", profile);
using var matcher = EcmaScriptMatcher.Bind(pattern);

Span<RegexCapture> groups = stackalloc RegexCapture[2];
var status = matcher.ExecNext("one two", groups, out var range);

if (status == RegexSearchStatus.Match)
{
    Console.WriteLine(matcher.LastIndex); // 3
}

Console.WriteLine(matcher.ReplaceAll("one two", "[$<word>]")); // [one] [two]
```

- `Exec` preserves JavaScript's exact empty-match behavior (it does not advance `LastIndex` past an empty match).
- `ExecNext` requires `g` or `y` and advances past zero-length matches (stepping a full surrogate pair under `u`/`v`)
  for safe caller iteration.
- `MatchAll` returns an immutable sequence of `EcmaScriptExecResult` objects containing numbered `Captures`, resolved
  `Names`, and optional `Indices` when `d` is set.

:::note
`EcmaScriptMatcher` is a typed regex host API, not a JavaScript runtime: JS type coercions, overridden properties,
`Symbol` dispatch, `RegExp.compile`, and JS callback functions are intentionally outside its surface.
:::

Try ECMAScript patterns with live `u`/`v` flag toggling in the [playground](/gregsex/playground/).
