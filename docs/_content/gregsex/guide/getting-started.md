---
title: Getting started
description: Install GregsEx, parse a pattern with an explicit flavor profile, and run low-allocating searches over spans.
---

GregsEx is a regular expression library for .NET with explicit, versioned flavor profiles: **ECMAScript 2025**,
**PCRE2 10.46**, **Oniguruma 6.9.10**, **XSD 1.1**, **XPath/XQuery 3.1**, **POSIX Issue 7 (BRE/ERE)**, and the
experimental **RegularCore** subset. It has no external runtime dependencies and targets `net10.0`, `net8.0`, and
`netstandard2.0`.

## Installation

Install the stable package from NuGet:

```sh
dotnet add package GregsEx
```

For development previews published from `main`, add the Feedz source alongside NuGet.org:

```sh
dotnet nuget add source https://f.feedz.io/sebastienros/gregsex/nuget/index.json --name gregsex-preview
dotnet add package GregsEx --prerelease
```

## Parse once, match repeatedly

A `RegexPattern` is immutable and safe to share across threads. For repeated searches, allocate a disposable
`RegexWorkspace` per concurrent caller and pass `ReadOnlySpan<char>` or `ReadOnlySpan<byte>`:

```csharp
using GregsEx;

var pattern = RegexPattern.Parse("[a-z]+", RegexProfiles.EcmaScript);

// One-shot convenience (creates temporary scratch storage; throws on execution failure)
Console.WriteLine(pattern.IsMatch("hello 42")); // True

// Reusable workspace (returns explicit status codes without allocating on warmed searches)
using var workspace = pattern.CreateWorkspace();
ReadOnlySpan<char> input = "hello 42";
var status = workspace.Find(input, 0, out var range);

if (status == RegexSearchStatus.Match)
{
    Console.WriteLine(input.Slice(range.Index, range.Length).ToString()); // hello
}
```

Workspace operations return `RegexSearchStatus`, keeping `Match`, `NoMatch`, `InvalidInput`, `DestinationTooSmall`,
`LimitExceeded`, `Cancelled`, and `TimedOut` distinct so failures never masquerade as `NoMatch`.

## Read capture offsets

Pass a caller-owned `Span<RegexCapture>` buffer of at least `pattern.GroupCount` slots (group `0` is the whole match).
`Participated` distinguishes an unmatched group from a group that matched the empty string:

```csharp
using GregsEx;

var pattern = RegexPattern.Parse(@"(?<key>[a-z]+)=(?<value>[0-9]+)", RegexProfiles.EcmaScript);
using var workspace = pattern.CreateWorkspace();
ReadOnlySpan<char> input = "count=42";
Span<RegexCapture> groups = stackalloc RegexCapture[3];

var status = workspace.FindCaptures(input, 0, groups, out var range);

if (status == RegexSearchStatus.Match && groups[2].Participated)
{
    var value = groups[2];
    Console.WriteLine(input.Slice(value.Index, value.Length).ToString()); // 42
}
```

:::note
Offsets always count the original input's native units: UTF-16 code units for `ReadOnlySpan<char>`, and bytes for
`ReadOnlySpan<byte>`. Always pass the full subject together with `startAt` rather than pre-slicing, so anchors and
lookbehind see the real boundary context.
:::

## Handle diagnostics without exceptions

Use `TryParse` when compiling untrusted or user-supplied patterns to inspect structured diagnostics with exact source
offsets:

```csharp
using GregsEx;

if (!RegexPattern.TryParse("(", RegexProfiles.EcmaScript, out _, out var diagnostic))
{
    Console.WriteLine($"{diagnostic.Code} at {diagnostic.Offset}");
}
```

## Try it live

Experiment with any profile — including .NET's `System.Text.RegularExpressions` for side-by-side comparison — directly
in the browser with the [GregsEx playground](/gregsex/playground/).

## Next steps

- Learn how flavor profiles and Unicode versions work in [Profiles and Unicode](profiles.md).
- Configure reusable storage and safety ceilings in [Workspaces and limits](workspaces-and-limits.md).
- Explore flavor-specific APIs for [ECMAScript](ecmascript.md), [PCRE2](pcre2.md), [Oniguruma](oniguruma.md),
  [XML Schema and XPath](xml.md), and [POSIX](posix.md).
