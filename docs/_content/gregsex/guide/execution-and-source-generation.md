---
title: Execution modes and source generation
description: Zero runtime code generation, Auto interpreted kernels, build-time [GeneratedPattern] kernels, KernelSource for third-party generators, and NativeAOT deployment.
---

GregsEx **never generates code at run time** — no `Reflection.Emit`, no expression trees, and no runtime JIT
compilation. Every execution mode behaves identically under RyuJIT, trimming, NativeAOT, WebAssembly, and .NET
Framework.

## Execution modes

| Mode | Behavior |
| --- | --- |
| `RegexExecutionMode.Auto` *(default)* | Selects semantic accelerators (SIMD literal scans, anchored fast paths) and, for eligible UTF-16 patterns, plans **interpreted kernels** on first reusable workspace search. |
| `RegexExecutionMode.Interpreted` | Runs the reference interpreter without accelerators or kernels — serves as the differential oracle. |

```csharp
using GregsEx;

var pattern = RegexPattern.Parse("((a)|b)+c", RegexProfiles.EcmaScript);
Console.WriteLine(pattern.ExecutionBackend); // Interpreted
Console.WriteLine(pattern.IsMatch("ababc")); // True
```

- `ExecutionBackend` reports `Compiled` **only** when build-time source-generated kernels are attached; Auto's
  interpreted kernels report `Interpreted`.
- Kernels are planned lazily on a pattern's first search through a reusable workspace, not during `Parse`, so patterns
  that are never searched pay zero planning cost.

## Optional source generator (`[GeneratedPattern]`)

For compile-time constant patterns, `GregsEx` ships an optional Roslyn source generator inside the same NuGet package.
It lowers eligible patterns through the exact same kernel planner as `Auto` and emits specialized C# kernels directly
into your assembly:

```csharp
using GregsEx;
using GregsEx.SourceGeneration;

internal static partial class Patterns
{
    [GeneratedPattern("((a)|b)+c")]
    internal static partial RegexPattern Core();

    [GeneratedPattern("((a)|b)+c", EcmaScriptFlags.None)]
    internal static partial RegexPattern Ecma();

    [GeneratedPattern(@"\p{L}+", EcmaScriptFlags.UnicodeSets, UnicodeVersion = UnicodeVersion.Unicode17_0)]
    internal static partial RegexPattern Unicode17Letters();
}
```

The generator also supports XPath flags, PCRE2 flags, and `GeneratedPatternFlavor.Xsd`. Shapes that the kernel planner
declines produce explicit build diagnostics (`GREGEX003`) instead of silently falling back or pretending to compile.
Source generation is strictly optional — ordinary runtime use never requires it.

## Calling `KernelSource` from another source generator

Roslyn source generators cannot observe each other's output, so another generator (such as Tint's TextMate grammar
generator) can invoke `GregsEx.SourceGeneration.KernelSource.TryEmit` directly from `GregsEx.Generator.dll` at build
time and bind the emitted kernels via `WithGeneratedKernels`:

```csharp
var result = GregsEx.SourceGeneration.KernelSource.TryEmit(
    pattern,
    OnigurumaOptions.CaptureGroup,
    "Plain",
    "Capture",
    OnigurumaCompileOptions.TextMate);

if (result.Status == KernelSourceStatus.Succeeded)
{
    // Emit result.PlainClass and result.CaptureClass, then bind at runtime:
    // OnigurumaPattern.Parse(pattern, RegexProfiles.OnigurumaTextMate, OnigurumaCompileOptions.TextMate)
    //     .WithGeneratedKernels(result.Fingerprint, Plain.Run, Capture.Run)
}
```

Every emitted kernel carries a structural fingerprint matching the library revision; if a mismatched revision is ever
supplied, GregsEx safely ignores the kernel and runs the interpreter.

## Trimming and NativeAOT

GregsEx sets `IsAotCompatible` on `net8.0` and `net10.0`, produces zero trim or AOT warnings across all public APIs,
and ships one runtime assembly (`GregsEx.dll`) with zero external runtime dependencies.
