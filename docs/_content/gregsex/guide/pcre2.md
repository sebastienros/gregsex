---
title: PCRE2 10.46
description: Managed PCRE2 10.46 standard 8-bit and 16-bit matcher with recursion, subroutines, backtracking verbs, partial matching, callouts, and substitution.
---

`Pcre2Profile` implements the **PCRE2 10.46 managed standard matcher** over raw 8-bit, UTF-8, raw 16-bit, and UTF-16
code units, retaining PCRE2's own Unicode 16.0 compatibility data independent of host tables.

## Native typed API

Use `Pcre2Functions.Parse` (or `TryParse`), `Pcre2Pattern`, `Pcre2Workspace`, and `Pcre2Iteration` to access the full
PCRE2 surface — recursion `(?R)`, subroutines `(?1)`, reset-start `\K`, backtracking control verbs (`(*PRUNE)`,
`(*SKIP)`, `(*COMMIT)`, `(*MARK:name)`), partial matching (`PartialSoft` / `PartialHard`), callouts, and bounded
substitution:

```csharp
using GregsEx;

var profile = RegexProfiles.Pcre2Utf16;
var pattern = Pcre2Functions.Parse("(?<word>a+)b", profile);

using var workspace = pattern.CreateWorkspace();
Span<Pcre2OffsetPair> pairs = stackalloc Pcre2OffsetPair[2];

var result = workspace.Match("zaab", 0, pairs);
if (result.Status == Pcre2MatchStatus.Match)
{
    Console.WriteLine($"{pairs[1].Start}, {pairs[1].End}"); // 1, 3
}

// Iterate all matches with a cumulative safety budget
using var iteration = workspace.CreateIteration();
while (true)
{
    var next = iteration.Next("zaab aab", pairs);
    if (next.Status != Pcre2MatchStatus.Match)
    {
        break;
    }

    Console.WriteLine($"Match [{pairs[0].Start}..{pairs[0].End}]");
}
```

## Substitution and marks

`Pcre2Workspace.Substitute` writes into a caller-owned buffer with `Pcre2SubstituteFlags` (`Global`, `Extended`,
`UnsetEmpty`, `OverflowLength`, `Literal`, `ReplacementOnly`), while `SubstituteString` / `SubstituteBytes` materialize
bounded owned outputs. When a pattern records a mark via `(*MARK:name)`, `result.MarkIndex >= 0` resolves to the mark
name through `pattern.GetMarkChars(result.MarkIndex)` or `pattern.GetMarkBytes(result.MarkIndex)`.

## Projecting to the generic `RegexPattern` API

Eligible patterns can be projected onto the shared `RegexPattern` / `RegexWorkspace` surface via `TryProject`:

```csharp
if (pattern.TryProject(Pcre2ProjectionPolicy.WholeSubjectValidated, out var generic, out var diagnostic))
{
    using var ws = generic!.CreateWorkspace();
    ws.Find("zaab", 0, out var range);
}
```

Patterns whose native behavior cannot be represented as ordinary validated match ranges (such as lookaround `\K`
producing reversed group-zero endpoints, or `NoUtfCheck` / `MatchInvalidUtf`) remain available through the typed
`Pcre2Workspace` API and expose their reasons in `pattern.ProjectionRestrictions`.

:::note
GregsEx implements PCRE2's managed standard matcher — not its native C ABI, native JIT, DFA matcher, 32-bit width,
EBCDIC mode, or serialized native bytecode.
:::
