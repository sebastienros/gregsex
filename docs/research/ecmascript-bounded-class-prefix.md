# ECMAScript bounded class prefixes

## Searching backwards from a required literal

For `([a-y]{1,3})needle(?=!)`, a long string of letters can force the matcher to try each possible start. Instead we search for `needle!` and check up to three preceding UTF-16 units with the existing class bitmap. This adapts the idea behind [Corvus SearchReverse](https://github.com/corvus-dotnet/Corvus.Regex.Ecma262/blob/b76d5073a0e538c3c99720685d6e40ca3f836c02/Solutions/Corvus.Regex.Ecma262/Engine/Matcher.cs#L1758) to GregsEx's candidate search.

- The leading class must be mandatory, have an exact bitmap and consume 1–32 units with a known upper bound. The selected literal must immediately follow it and span at least two units. A pure positive lookahead can supply part or all of that literal.
- Search starts at the caller's lower bound plus the minimum width. Walk back to the earliest legal start for the hit. A later hit cannot admit an earlier start because its class run would cover the earlier prefix within the same bounds. If the run is too short, advance one unit past the literal's **start** to keep overlapping hits.
- The matcher decides greedy and lazy priority, assertions, captures and `lastIndex`. Scans and class checks charge the work budget. Sticky matching bypasses candidate search. Optional, unbounded, wider and Unicode-aware prefixes keep their previous paths.
- The plan stores one additional integer and reuses `FirstSet`. No new lookup tables, workspace buffers, public APIs or Jint changes are required.

## Repeated searches

BenchmarkDotNet means in **ns/op**. Each pair compares #52 with the new implementation. The second pair ran in reverse order. All 12 rows in both pairs recorded **0 B/op and 0 / 0 / 0 Gen 0 / 1 / 2 collections per 1,000 operations**. The raw MemoryDiagnoser samples covered 7,009,392 and 6,944,512 operations before, 7,305,392 and 6,864,016 after.

| Input | Before 1 | After 1 | Before 2 | After 2 |
| --- | ---: | ---: | ---: | ---: |
| bounded | 433,185.94 | 512.43 | 859,321.88 | 636.61 |
| bounded-bad | 242,333.53 | 3,286.56 | 268,132.14 | 2,976.99 |
| bad-class | 80,564.22 | 11,147.81 | 78,062.80 | 10,223.80 |
| bad-middle | 122,695.00 | 10,350.94 | 218,911.39 | 10,419.98 |
| bounded-short | 365.70 | 398.78 | 389.77 | 406.08 |
| short | 417.45 | 407.89 | 421.34 | 426.04 |
| sparse | 859.64 | 886.85 | 839.89 | 897.37 |
| dense | 992.97 | 901.97 | 1,239.69 | 1,358.30 |
| miss | 493.36 | 583.22 | 485.95 | 499.17 |
| false-hit | 487.71 | 488.65 | 571.86 | 489.95 |
| prefix | 713.60 | 928.47 | 745.95 | 854.77 |
| sticky-miss | 47.19 | 46.24 | 42.38 | 48.38 |

The largest gain comes from skipping 2,048 letters before a valid match. With 200 invalid `zzzneedle!` prefixes, the variable-width case also avoids repeated matcher calls. The fixed-width `{3}` cases reject 820 invalid prefixes, including `azc` where only the middle unit fails.

**Trade-off.** On an immediate `abcneedle!` hit the variable-width check added 16–33 ns (4–9%). Sparse and literal-prefix timings also rose in both pairs. The literal-prefix control does not use this reverse walk. Host load varied and several confidence intervals were wide, so these short runs support a workload-specific conclusion only.

## Matcher creation and garbage collection

These benchmarks parse and dispose a matcher with its default workspace on every operation. Bounded uses the variable-width pattern above. Long uses a fixed class repeat and 256 literal `n` units before the lookahead. **ReservedBytes stayed at 492,352 B for bounded and 492,640 B for long** across all runs. Setup also checked that repeated execution kept the same reservation for the bounded short hit.

Gen 0, Gen 1 and Gen 2 counts were identical within each sample. Each GC column gives the value **for each generation**, without summing them. B/op and rates use the raw MemoryDiagnoser byte and operation counts.

| Pattern | Run | µs/op | B/op | GC per 1,000 ops per gen | Raw GC per gen | Raw bytes | Ops |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Bounded | Before 1 | 119.5 | 498496.0 | 153.25 | 255 | 829497376 | 1664 |
| Bounded | After 1 | 124.0 | 498497.0 | 153.75 | 246 | 797595184 | 1600 |
| Bounded | Before 2 | 118.5 | 498495.8 | 153.13 | 196 | 638074632 | 1280 |
| Bounded | After 2 | 122.5 | 498496.7 | 153.52 | 253 | 821522576 | 1648 |
| Long | Before 1 | 193.0 | 578879.5 | 152.99 | 164 | 620558856 | 1072 |
| Long | After 1 | 185.4 | 578880.8 | 153.49 | 167 | 629822304 | 1088 |
| Long | Before 2 | 192.0 | 578880.8 | 153.49 | 167 | 629822304 | 1088 |
| Long | After 2 | 243.2 | 578901.8 | 152.08 | 73 | 277872880 | 480 |

Compilation still allocates about 486.81 KiB per bounded pattern. It took 4–4.5 µs longer in these two pairs. The long-pattern timing varied considerably. Reusing a matcher avoids paying those creation costs per search. The extra short-hit controls in this series measured 377.4 → 362.1 ns and 349.5 → 419.0 ns, both with 0 B/op and no collections. This variation makes the size of the short-input penalty uncertain. CPU load at the start of each run was 46%, 13%, 23% and 26% in before/after/after/before order.

## Reproducing the comparison

Use `34e2c3b` for the #52 runtime with the new benchmarks and `d2ef9e1` for the optimized runtime. In each checkout run the following command.

```sh
dotnet run -c Release --project benchmarks/GregsEx.Benchmarks -- --filter '*RequiredLiteralBenchmarks*' --iterationTime 200
```

Local runs used a standalone driver with the same benchmark source and swapped Release DLLs, BenchmarkDotNet 0.15.8 ShortRun with MemoryDiagnoser, SDK 10.0.302, .NET 10.0.15, concurrent workstation GC, Windows 11 x64 24H2 and a Xeon W-2225 (4 physical cores, 8 threads, `DOTNET_PROCESSOR_COUNT=3`). CPU load snapshots in execution order were 65%, 16%, 11% and 17% on a shared machine. These are point samples. Execution used the benchmark at `cd3c415`. The separate compilation series used `34e2c3b`, which also reports reserved storage at setup. The execution method and inputs stayed the same.

## Verification

- Release restore, build and pack passed. The package contains one runtime DLL per target and the optional analyzer.
- All 48 focused cases passed, including 17 new cases for overlapping hits, nonzero starts, captures, priority, negated sets, surrogate units, fallback boundaries, work limits and reuse. Default suite 26,375 passed, .NET 8 asset 26,361 passed, .NET Standard 2.0 asset 26,294 passed. No skips.
- Trimmed JIT and NativeAOT smoke tests passed on win-x64, including 2,357 native corpus cases. NativeAOT used `-p:RuntimeFrameworkVersion=10.0.15`.
- Local differential check against Node 24.12.0 (V8 13.6.233.17-node.37) matched status, ranges, captures and `lastIndex` across 228,928 calls, 27,277 hits and 1,504 pattern/flag combinations.
- [Jint #4300](https://github.com/sebastienros/jint/pull/4300) at `00c00cc2` built for all five targets after applying the vendoring transforms to the local sources. The .NET 10 filters passed 1,036 regex and URLPattern tests, 33 public-interface tests and 4,806 selected Test262 cases with no skips. Only the two vendored engine files changed in that local check.
