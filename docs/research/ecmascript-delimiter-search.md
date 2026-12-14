# ECMAScript delimiter search and sticky bounds

## Why this helps

For `([a-z]{1,3}):(?=[0-9])`, #53 can establish that a colon exists but can still try the matcher at each preceding letter. The new path finds the colon and checks at most three preceding units. Sticky matches at a known start only need to search offsets 1 through 3, even if the remaining input is very long.

- Use the existing reverse check for a single UTF-16 unit only when the exact leading class bitmap excludes it. The leading class must be mandatory and bounded by 32 units, as in #53. Unicode-aware patterns retain their existing paths.
- If the preceding run is too short, a later valid run cannot cross that delimiter. Resume at the next class member using the existing set scan. This skips a block of separators in one scan. When the delimiter itself belongs to the class, this argument does not hold and the old path remains in use.
- For sticky searches with a known class bound, cap the required-literal check at the maximum offset plus the literal length, clipped to the input. This also covers longer literals from #53 and positive lookaheads. Charge work for the bounded window on a miss.
- Candidate selection leaves capture priority, assertions and `lastIndex` to the matcher. There are no new plan fields, workspace buffers, public APIs or Jint-specific changes.

## BenchmarkDotNet results against #53

Mean search time in **ns/op**. Each pair uses the same inputs. The delimiter workloads use `([a-z]{1,3}):(?=[0-9])`. The control retains #53's longer literal.

| Shape | Before 1 | After 1 | Before 2 | After 2 | Before 3 | After 3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| delimiter | 634,026.30 | 488.75 | 558,638.12 | 350.85 | 497,468.75 | 331.11 |
| delimiter-sticky | 2,137.06 | 67.06 | 1,572.55 | 76.08 | 1,853.21 | 54.42 |
| delimiter-dense | 403.02 | 486.77 | 357.42 | 382.53 | 373.12 | 437.76 |
| delimiter-miss | 87.90 | 114.23 | 97.57 | 108.36 | 93.08 | 117.67 |
| delimiter-short | 279.26 | 283.87 | 278.80 | 445.43 | 431.29 | 300.57 |
| bounded-short (control) | 404.32 | 400.43 | 599.11 | 403.38 | 432.16 | 590.40 |

A hit after 2,048 letters fell from 497–634 µs to 331–489 ns. The sticky miss over 65,536 letters fell from 1.57–2.14 µs to 54–76 ns.

**Trade-offs.** Skipping 2,048 colons before a hit cost 25–84 ns more, and missing on 2,048 letters cost 11–26 ns more across all three pairs. Immediate hits and the control varied in both directions. CPU load at launch was consistently higher for the baseline, including the third pair after verification. These shared-host ShortRun samples have wide confidence intervals. The size of the speedup is workload-specific and small differences need a quieter machine to quantify.

## Allocations, GC and storage

All six warmed searches in all runs measured **0 B/op and 0 / 0 / 0 Gen 0 / 1 / 2 collections per 1,000 operations**. The execution sample column counts MemoryDiagnoser operations across those six rows. Reserved storage remained **492,304 B** for the delimiter matcher and **492,352 B** for the control. Setup checks captures and stable storage across repeated calls.

The remaining measurements cover parsing and disposing the delimiter matcher including its default workspace. Each generation recorded the same collection count within a run. Both GC columns report the value for each generation individually. Creation allocated about 485.66 KiB/op on both versions. Compilation times varied in both directions.

| Run | Launch CPU | Execution sample | Create µs/op | B/op | GC/1k per gen | Raw GC per gen | Raw bytes | Create ops |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Before 1 | 100% | 3845648 | 185.7 | 497320.6 | 153.47 | 248 | 803670056 | 1616 |
| After 1 | 77% | 8075568 | 132.5 | 497320.0 | 153.23 | 228 | 740012168 | 1488 |
| Before 2 | 100% | 4101264 | 145.0 | 497320.4 | 153.41 | 243 | 787755584 | 1584 |
| After 2 | 52% | 6352144 | 195.0 | 497319.9 | 153.13 | 147 | 477427136 | 960 |
| Before 3 | 96% | 3812176 | 135.1 | 497320.8 | 153.53 | 226 | 732056184 | 1472 |
| After 3 | 20% | 7922416 | 132.9 | 497320.3 | 153.34 | 211 | 684312768 | 1376 |

## Reproduction

Run at `984272d` (#53 runtime with the added benchmarks) and `7052007` (optimized).

```sh
dotnet run -c Release --project benchmarks/GregsEx.Benchmarks -- --filter '*delimiter*' '*CompileDelimiter*' '*bounded-short*' --iterationTime 200
```

Local measurements used a standalone driver with the same benchmark source and swapped Release DLLs, BenchmarkDotNet 0.15.8 ShortRun with MemoryDiagnoser, SDK 10.0.302, .NET 10.0.15, concurrent workstation GC, Windows 11 x64 24H2 and a Xeon W-2225 (4 physical cores, 8 threads, `DOTNET_PROCESSOR_COUNT=3`). Pairs 1 and 3 ran before then after. Pair 2 reversed the order.

## Verification

- Release restore, build and pack passed. The package contains one runtime DLL per target and the optional generator.
- All 60 focused cases passed, including 12 added for disjoint and overlapping classes, scoped case folding, nonzero starts, captures, surrogate units, retries, sticky bounds, work limits and reuse. Default suite 26,387 passed, .NET 8 asset 26,373 passed, .NET Standard 2.0 asset 26,306 passed. No skips.
- Trimmed JIT and NativeAOT smoke tests passed on win-x64, including 2,357 native corpus cases. NativeAOT used `-p:RuntimeFrameworkVersion=10.0.15`.
- Local differential check against Node 24.12.0 (V8 13.6.233.17-node.37) matched status, ranges, captures and `lastIndex` across 527,616 calls, 54,086 hits and 2,464 pattern/flag combinations.
- [Jint #4300](https://github.com/sebastienros/jint/pull/4300) at `00c00cc2` built for all five targets after applying the vendoring transforms to the local sources. The .NET 10 filters passed 1,036 regex and URLPattern tests, 33 public-interface tests and 4,806 selected Test262 cases with no skips. Only the two vendored engine files changed in that local check.
