---
title: Workspaces and limits
description: Reuse mutable scratch storage safely across searches and enforce finite compile, work, memory, and timeout bounds.
---

GregsEx separates **immutable compiled plans** (`RegexPattern`, `Pcre2Pattern`, `OnigurumaPattern`) from **exclusively
owned mutable scratch storage** (`RegexWorkspace`, `EcmaScriptMatcher`, `Pcre2Workspace`, `OnigurumaWorkspace`).

## Sharing patterns and owning workspaces

- Share a parsed pattern freely across threads.
- Give each concurrent operation its own workspace or typed session. Active concurrent use of the same workspace is
  rejected rather than silently corrupting state.
- Dispose workspaces when done (`using var workspace = pattern.CreateWorkspace();`).

Workspaces reserve capture capacity at creation and **do not grow silently by default**. Call `workspace.Reserve(...)`
to grow capacity transactionally ahead of time, or pass `RegexWorkspaceOptions` with `allowGrowth: true` when explicit
growth is desired:

```csharp
using GregsEx;

var pattern = RegexPattern.Parse("(a|b)+c", RegexProfiles.EcmaScript);
using var workspace = pattern.CreateWorkspace();

ReadOnlySpan<char> subject = "ababc";
var status = workspace.Find(subject, 0, out var range);
```

## Compile limits

Bound untrusted patterns at parse time with `RegexCompileLimits` inside `RegexCompileOptions`:

```csharp
var compileOptions = new RegexCompileOptions(
    inputKind: RegexInputKind.Utf16,
    executionMode: RegexExecutionMode.Auto,
    limits: new RegexCompileLimits(
        maxPatternUnits: 8_192,
        maxNestingDepth: 64,
        maxInstructions: 32_768,
        maxCaptureGroups: 128),
    defaultMatchLimits: new RegexMatchLimits(
        maxWork: 250_000,
        maxWorkspaceBytes: 4 * 1024 * 1024));

if (!RegexPattern.TryParse(userPattern, RegexProfiles.EcmaScript, out var pattern, out var diagnostic, compileOptions))
{
    Console.WriteLine($"{diagnostic.Code} at offset {diagnostic.Offset}");
}
```

## Match limits, timeouts, and cancellation

Pass `RegexMatchOptions` on any search to enforce tighter per-call limits, a wall-clock timeout, or a
`CancellationToken`. Per-call limits may lower — never raise — the pattern's retained safety ceilings:

```csharp
using var cts = new CancellationTokenSource();

var options = new RegexMatchOptions
{
    CancellationToken = cts.Token,
    Timeout = TimeSpan.FromMilliseconds(100),
    Limits = new RegexMatchLimits(maxWork: 100_000)
};

var status = workspace.IsMatch("hello", options: options);

if (status != RegexSearchStatus.Match && status != RegexSearchStatus.NoMatch)
{
    throw new RegexExecutionException(workspace.LastFailure);
}
```

:::caution
A work budget bounds abstract engine operations deterministically, not wall-clock time. Backtracking, recursion, and
backreferences remain bounded operations rather than a guarantee of linear execution time; combine `MaxWork` with
`Timeout` or `CancellationToken` when serving untrusted patterns or inputs.
:::

## Status codes vs exceptions

| Outcome | `RegexSearchStatus` | `workspace.LastFailure.Code` |
| --- | --- | --- |
| Matched | `Match` | `None` |
| No match | `NoMatch` | `None` |
| Malformed UTF / illegal XML char / bad start boundary | `InvalidInput` | `InvalidEncoding`, `InvalidInputDomain`, or `InvalidStartBoundary` |
| Capture span shorter than `GroupCount` | `DestinationTooSmall` | `DestinationTooSmall` (`RequiredCapacity` set) |
| Work or workspace ceiling exhausted | `LimitExceeded` | `WorkLimitExceeded`, `WorkspaceCapacityExceeded`, or `WorkspaceLimitExceeded` |
| Cancellation requested | `Cancelled` | `Cancelled` |
| Deadline elapsed | `TimedOut` | `TimedOut` |

One-shot conveniences like `pattern.IsMatch(...)` throw `RegexExecutionException` on non-match failures; reusable
workspace methods return the status directly without throwing.
