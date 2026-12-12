---
title: Performance and platforms
description: Allocation model, BenchmarkDotNet shared-workload measurements across flavors and .NET BCL Regex, and target framework matrix.
---

GregsEx separates cold setup (parsing, workspace creation, optional growth, and owned string outputs) from warmed
searches. Warmed `IsMatch`, `Find`, and `FindCaptures` calls operate over borrowed spans and caller-owned capture
buffers with **0 B/op** allocations on steady-state paths.

## Target frameworks

The `GregsEx` NuGet package ships three target assets from the same codebase:

| Target | Notes |
| --- | --- |
| `net10.0` | Full SIMD acceleration (`SearchValues<string>`, Arm64 NEON / x86 AVX2 paths), Auto interpreted kernels, NativeAOT & trimming safe |
| `net8.0` | Full span APIs, Auto interpreted kernels, NativeAOT & trimming safe |
| `netstandard2.0` | Polyfilled runtime for .NET Framework (`net472+`) and older hosts, strong-named with `GregsEx.snk` |

## Shared-workload measurements

Measurements below come from BenchmarkDotNet 0.15.8 (`ShortRunJob`, `MemoryDiagnoser`) on .NET 10.0.11, Apple M4 Pro,
macOS 15.8.1 (Arm64 RyuJIT). Setup verifies exact match status, capture offsets, and backend identity outside measured
methods. These are matching-only microbenchmarks, not universal flavor rankings.

### All GregsEx flavors (`((a)|b)+c` against `bbaaac`)

Mean nanoseconds per operation for boolean matching with default flags:

| Flavor | Interpreted (ns/op) | Source-generated (ns/op) |
| --- | ---: | ---: |
| RegularCore | 750.08 | 57.95 |
| ECMAScript | 259.97 | 62.18 |
| XSD | 201.22 | 37.52 |
| XPath | 410.36 | 38.69 |
| POSIX ERE | 660.90 | N/A |
| PCRE2 | 8,104.31 | 39.15 |

### ECMAScript vs .NET BCL (`System.Text.RegularExpressions`)

Matching `((a)|b)+c` on a short subject (`bbaaac`) and a long subject (256 `a`s followed by `c`). Allocations are raw
MemoryDiagnoser byte/op totals:

| Workload | Tier | ECMAScript (ns/op) | ECMAScript (B/op) | BCL (ns/op) | BCL (B/op) |
| --- | --- | ---: | ---: | ---: | ---: |
| Short `IsMatch` | Interpreted | 259.97 | 0 | 210.07 | 0 |
| Short `IsMatch` | Source-generated | 62.18 | 0 | 39.11 | 0 |
| Long `IsMatch` | Interpreted | 6,239.03 | 0 | 5,311.35 | 0 |
| Long `IsMatch` | Source-generated | 264.64 | 0 | 1,723.00 | 0 |
| Short captures | Interpreted | 341.79 | 0 | 279.66 | 768 |
| Short captures | Source-generated | 92.58 | 0 | 131.09 | 768 |

GregsEx writes capture offsets into a caller-owned `Span<RegexCapture>` buffer without allocating `Match` or `Group`
objects. See the repository's [full performance report](https://github.com/sebastienros/gregsex/blob/main/docs/release/performance.md)
and [kernel interpreter note](https://github.com/sebastienros/gregsex/blob/main/docs/research/kernel-interpreter.md) for
complete methodology and NativeAOT figures.
