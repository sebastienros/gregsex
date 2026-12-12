# ECMAScript required literals, 2026-12-12

## What changed

[Corvus Program.RequiredOffset](https://github.com/corvus-dotnet/Corvus.Regex.Ecma262/blob/b76d5073a0e538c3c99720685d6e40ca3f836c02/Solutions/Corvus.Regex.Ecma262/Engine/Program.cs)
uses the distance to a mandatory literal to locate candidate starts. GregsEx already did this in
its atomic sequence plan. The general executor checked only whether the literal was present.
For `([a-y]{3})needle(?=!)`, a single occurrence followed by `?` defeated that check.

The first implementation scans for `needle` starting three units beyond the next possible start.
Each occurrence admits a candidate three units earlier. The original executor verifies the
classes, assertion and captures on the full subject. A failed candidate still advances by one
unit, so overlapping occurrences remain visible. Sticky searches stay at the requested start.

This implementation uses existing GregsEx nodes, span searches and work accounting. It keeps
existing literal prefixes and requires a run of at least two units. Only legacy mode with a
proven fixed distance qualifies. A minimum distance alone is insufficient for a variable repeat
or a Unicode dot that can consume a surrogate pair. The compiler also records the longest run
as a slice and creates its string once, eliminating repeated copies of growing prefixes.

## Positive lookaheads and single starts

[Corvus's quick check](https://github.com/corvus-dotnet/Corvus.Regex.Ecma262/blob/b76d5073a0e538c3c99720685d6e40ca3f836c02/Solutions/Corvus.Regex.Ecma262/Engine/Program.cs#L1514)
uses the fact that a positive lookahead constrains the input at the current position. For a
fixed legacy offset, GregsEx can now extend a mandatory run with a case-sensitive literal
lookahead. The search for `needle(?=!)` uses `needle!` while the match still ends before
the exclamation mark. The compiler ends the run at the assertion, so a following consuming
atom starts at the same position as the lookahead. A partial literal from a complex body
is discarded. A negative assertion cannot contribute a required literal.

A sticky search or a non-multiline start anchor has a single possible start. When the offset
is exact the executor compares there once, without scanning or charging for unrelated trailing
text. A variable-width prefix keeps the ordinary lower-bound check.

## Follow-up measurements

Compare the same benchmark command below at `c4a9c20` (the first implementation with expanded
benchmarks) and `f622b0f` (lookahead and single-start checks). These are separate paired runs
on the same Windows host with the same configuration as the first measurements. Sampled CPU
load was 6%, 12%, 19% and 11% in run order (before 1, after 1, after 2, before 2).
The literal prefix case uses `(a)bcneedle(?=!)`. The class control repeats `zzzneedle!`.

| Workload | Before 1 | After 1 | Before 2 | After 2 |
| --- | ---: | ---: | ---: | ---: |
| 820 failed lookaheads, then hit | 339 µs | 0.906 µs | 333 µs | 0.842 µs |
| Same failures with a literal prefix | 405 µs | 0.777 µs | 265 µs | 0.800 µs |
| Sticky miss, 65,536 letters | 4,888 ns | 47.5 ns | 3,957 ns | 51.1 ns |
| Failed lookahead, 8,192 letters, then hit | 1,171 ns | 877 ns | 1,251 ns | 943 ns |
| Failed lookahead, 8,192 letters, no later hit | 1,041 ns | 486 ns | 872 ns | 487 ns |
| 820 failed character classes, then hit | 115 µs | 101 µs | 95.9 µs | 104 µs |
| Literal absent, 8,192 letters | 502 ns | 582 ns | 486 ns | 525 ns |
| Immediate hit | 516 ns | 377 ns | 422 ns | 410 ns |
| Compile and dispose | 189 µs | 188 µs | 264 µs | 190 µs |

The dense lookahead case was **374–395× faster** and the sticky miss was **77–103× faster** than the first implementation. The absent-literal case cost 39–81 ns more (8–16%). The class-failure control moved in opposite directions. Its candidates contain `needle!`, so the executor still has to verify the preceding class. MemoryDiagnoser reported zero managed bytes for each warmed search and 565.31 KiB per compile on both builds.

Raw compile totals in run order were 591,616,528 bytes / 1,022 operations, 632,136,288 / 1,092,
626,927,320 / 1,083 and 587,563,728 / 1,015.

## First implementation measurements

The benchmark uses the public ECMAScript matcher with `([a-y]{3})needle(?=!)`. Each cell gives the BenchmarkDotNet mean for one run. The two pairs ran in opposite orders on a shared Windows 11 x64 Xeon W-2225 host, .NET SDK 10.0.302, runtime 10.0.15, BenchmarkDotNet 0.15.8 ShortRun with MemoryDiagnoser, 200 ms iteration target, `DOTNET_PROCESSOR_COUNT=3`. Both sides used the same benchmark source in a standalone runner referencing the respective Release DLL. The original runtime was built at `4b9e60d` and the changed runtime contains the source in `23a9b5e`.

| Workload | Before 1 | After 1 | Before 2 | After 2 |
| --- | ---: | ---: | ---: | ---: |
| Failed assertion, 8,192 letters, then hit | 2,065 µs | 1.17 µs | 2,019 µs | 1.60 µs |
| Failed assertion, 8,192 letters, no later hit | 2,014 µs | 0.845 µs | 2,038 µs | 0.909 µs |
| 820 failed assertions, then hit | 1,764 µs | 306 µs | 1,894 µs | 325 µs |
| Literal absent, 8,192 letters | 465 ns | 475 ns | 457 ns | 477 ns |
| Immediate hit | 617 ns | 442 ns | 555 ns | 436 ns |
| Compile and dispose | 214 µs | 195 µs | 292 µs | 334 µs |
| Allocated per compile | 635.28 KiB | 565.31 KiB | 635.28 KiB | 565.31 KiB |

The largest gains occur when one early false hit previously forced thousands of retries. Dense retries were about **5.8× faster** in both pairs. Literal-absent misses took 2–4% longer on this host. Compile time moved in opposite directions across the pairs, so there is no consistent compile speedup. MemoryDiagnoser reported **11% less allocation per compile** and zero measured managed bytes for each warmed search row. These are local results for specific patterns on a shared host.

Sampled CPU load in execution order was 30% (before 1), 34% (after 1), 13% (after 2) and 25% (before 2).
MemoryDiagnoser's raw compile totals in the same order were 658,984,480 bytes / 1,013 operations,
476,418,200 / 823, 473,523,216 / 818 and 528,227,912 / 812. The plan adds an integer offset
and uses the existing literal reference. The first 64 KiB baseline trial exceeded the public
default work limit on sparse and dense inputs. Both builds in the table used smaller inputs
and the same default work limit.

Run the [benchmark class](../../benchmarks/GregsEx.Benchmarks/EcmaScript/RequiredLiteralBenchmarks.cs)
at the benchmark-only commit `1b5da25` for the baseline and `23a9b5e` for the changed engine.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '3'
dotnet run -c Release --project benchmarks/GregsEx.Benchmarks -- --filter '*RequiredLiteralBenchmarks*' --iterationTime 200
```

## Cross-engine observations before the lookahead change

A separate development probe compared the Jint-style host-sized GregsEx Boolean executor
with Corvus b76d507 public IsMatch, compiled from local net10 sources. Both reused patterns
and agreed on all 12 Boolean answers. The probe used Unicode 17 profiles, legacy mode, a
large work budget, no timeout, tiered compilation disabled and seven timed batches per row.
The table shows selected medians from the changed build run (26% initial CPU load).
The APIs have different call overhead. These figures do not measure end-to-end Jint or
replace the release suite's BCL comparisons.

| Boolean search | Changed GregsEx | Corvus |
| --- | ---: | ---: |
| `abcdefghij` miss | 4.19 µs | 110 µs |
| `ZZQ` ignore-case miss | 2.35 µs | 108 µs |
| `\d+` miss | 3.69 µs | 117 µs |
| `a.*a` hit | 65 ns | 27 ns |
| `([a-y]{3})needle` on abcneedle | 59 ns | 18 ns |
| Sparse assertion retries | 9.30 µs | 2,867 µs |
| Dense assertion retries | 3,001 µs | 2,563 µs |

Long inputs use the 65,536-letter a–y generator from EcmaScanBenchmarks. Sparse retries
surround it with `abcneedle?` and `abcneedle!`. Dense retries use 6,500 copies of
`abcneedle?` followed by `abcneedle!`. In the earlier probe the original GregsEx took
18.2 ms and 17.3 ms respectively under 100% sampled CPU load, so use the paired
BenchmarkDotNet results above for the effect of this change.

The follow-up addresses repeated VM entry for literal lookaheads. The fixed cost of short
Boolean searches and nonliteral assertions remain candidates for separate investigation.
The implementation stays in the two files already imported by
[Jint PR 4300](https://github.com/sebastienros/jint/pull/4300).

## Follow-up verification

The Release build at the follow-up source passed without warnings. The default suite
passed 26,358 tests, including all 31 required-literal cases. The net8.0 and netstandard2.0
assets passed 26,344 and 26,277 tests on the .NET 10 host. Pack, trimmed JIT and Windows
x64 NativeAOT smoke passed, the latter with RuntimeFrameworkVersion=10.0.15 and 2,357
native ECMAScript corpus cases.

A local cross-check against Node.js 24.12.0 (V8 13.6.233.17-node.37) covered 12 prefixes,
10 assertions, five continuations and five flag combinations (g, y, gu, gy, gi). Across
every start on 15 short ASCII subjects, 222,000 calls agreed on status, match range,
capture participation and ranges, and lastIndex. There were 30,521 successful matches.
This supplementary probe leaves the repository's pinned oracle fixtures unchanged.

## First implementation compatibility checks

On the same Windows host, the Release build was warning-free. The default suite passed
26,342 tests including Framework, and the net8.0 and netstandard2.0 assets passed
26,328 and 26,261 tests on the .NET 10 host. Pack and trimmed JIT smoke passed. The
default NativeAOT restore hit NU1903 for ILCompiler 10.0.10. Publishing with
`-p:RuntimeFrameworkVersion=10.0.15` and warnings as errors succeeded. The executable
passed the smoke checks including 2,357 native ECMAScript corpus cases.

At Jint 00c00cc28fa6d8d063a54b4a5b39746c3ad408d8, the sync script read local source
in place of the GitHub archive. Its transforms and patch changed only EcmaAccelerator.cs
and EcmaExecutor.cs relative to the PR. All five Jint targets built. The sync workflow's
.NET 10 filters passed 1,036 Jint tests, 33 public-interface tests and 4,806 Test262
cases (suite b0d6185d). No cases in these runs failed or were skipped.
