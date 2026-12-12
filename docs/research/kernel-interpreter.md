# Kernel interpreter prototype

**Status: adopted.** After this prototype, GregsEx removed runtime compilation (`Compile()`, FastExpressionCompiler,
the Auto-compilation switch and its build assets). `Auto` became the default mode, and it attaches these interpreted
kernels wherever the planner lowers a pattern ([compilation.md](../specs/compilation.md)). The measurements below
were taken before that change, with FEC still present. They are kept as recorded. The benchmark's engines are now
`interpreted`, `auto` (interpreted kernels) and `source-generated`.

Question: can patterns get most of the compiled-kernel speed where runtime code generation is unavailable (NativeAOT,
trimmed applications, the netstandard2.0 asset), without GregsEx emitting IL or machine code of its own?

Prototype: [`CoreKernelInterpreter`](../../src/GregsEx/Execution/Compiled/CoreKernelInterpreter.cs) runs the same
validated `CoreKernelPlan` that `CoreKernelLowering` turns into an expression tree for FEC, under the same `CoreKernel`
contract: result codes, work counts, capture slots, backtrack-stack encoding, step budget and cancellation polling. Each
plan node becomes one pre-decoded instruction whose opcode is specialized when the interpreter is built (direction, run
kind, capture tracking, start-unit dispatch). The plan's fused nodes (literal runs, vectorized class runs, possessive
loops, first-unit filters at splits, search prefilters) are kept, and run through the same `SearchValues` helpers the
compiled kernels call. It needs no dynamic code.

During the prototype, an internal helper wrapped a pattern through `RegexPattern.WithGeneratedKernels`, so the
interpreter sat behind the executors that served `Compile()` and `[GeneratedPattern]`, and nothing selected it outside
tests and benchmarks. Auto now attaches it directly.

## Correctness evidence

`KernelInterpreterParityTests` (removed with FEC, in the commit that adopted the interpreter) used the FEC kernel as the
oracle at the kernel boundary. It covers every plan lowered from the RegularCore, seeded fuzz,
ECMAScript, PCRE2, XSD/XPath and Oniguruma subexpression-call suites. For every input and start offset, with and without
capture tracking, it requires the same result code, work count and capture slots. It also checks a sample under a small
step budget with a polling guard, and under a stack small enough to overflow, and compares the final backtrack stacks.
End-to-end checks compare interpreter-kernel patterns with the reference interpreter (`IsMatch`, `Find`, `FindCaptures`)
for the ECMAScript and RegularCore suites.

Run on 2026-12-11: 8/8 passed on the net10.0 test host (`--filter-class ...KernelInterpreterParityTests`, 10 min 21 s).
Since the adoption, the kernel differential suites compare the interpreted kernels with the Interpreted oracle on the
net10.0, net8.0 and netstandard2.0 assets.

## Benchmark

[`KernelInterpreterBenchmarks`](../../benchmarks/GregsEx.Benchmarks/Compiled/KernelInterpreterBenchmarks.cs) uses the
`CompiledShapeBenchmarks` text and workload: all matches over 64 KiB through `RegexWorkspace.Find`. Setup cross-checks
every engine against the reference interpreter. Only shapes the kernel planner lowers are included: 6 of 7 RegularCore
shapes and 4 of 9 ECMAScript shapes. The others are served by a direct accelerated plan on every tier. Engines:

- `auto-noncompiled`: Auto with runtime compilation not permitted, what NativeAOT and trimmed applications get today.
- `kernel-interpreter`: the prototype.
- `fec-compiled`: `Compile()`. JIT only; NA under NativeAOT.
- `source-generated`: `[GeneratedPattern]`, the upper bound under NativeAOT.
- `interpreted`: the reference interpreter, in the raw results only.

Command, run from `benchmarks/GregsEx.Benchmarks` after a Release build:

```sh
dotnet bin/Release/net10.0/GregsEx.Benchmarks.dll --filter "*KernelInterpreterBenchmarks*" --runtimes nativeaot10.0 --job short
```

This runs the class's `[ShortRunJob]` on JIT and a ShortRun job on NativeAOT: 3 warmups, 3 iterations, one launch each.

**Host conditions (actual):**
- Cloud VM with an Intel Xeon @ 2.10 GHz, 4 vCPUs, 15 GiB RAM.
- Ubuntu 24.04.5 container, kernel 6.18.44.
- .NET SDK 10.0.405, runtime 10.0.16, X64 RyuJIT and X64 NativeAOT; BenchmarkDotNet 0.15.8.
- 2026-12-11, 20:23–20:38 UTC.
- Load average before 0.85/1.08/1.40, after 1.00/1.50/2.09. No other job of this session was running.
- Other tenants of the host are unknown.

### Results (mean µs per 64 KiB scan)

| Shape | NativeAOT: Auto today | NativeAOT: kernel interpreter | NativeAOT: `[GeneratedPattern]` | JIT: kernel interpreter | JIT: `Compile()` (FEC) |
| --- | ---: | ---: | ---: | ---: | ---: |
| core `(the\|and\|of) ([a-z]+)` | 2,926 | 441 | 311 | 348 | 276 |
| core `(wi\|ri)n[a-z]*` | 910 | 166 | 128 | 123 | 109 |
| core `(a\|b)*c` | 6.7 | 7.1 | 7.1 | 6.7 | 7.0 |
| core `(ERROR\|WARN) ([a-z]+)` | 1,451 | 191 | 159 | 125 | 119 |
| core `[a-z]+(ing\|ed)` | 6,778 | 1,451 | 1,107 | 1,244 | 1,017 |
| core `t[a-z]*e` | 1,260 | 272 | 209 | 172 | 181 |
| ecma `/error\|warn/i` | 334 | 271 | 205 | 196 | 167 |
| ecma `/(the\|and\|of) ([a-z]+)/i` | 1,362 | 481 | 322 | 362 | 283 |
| ecma `/[a-z]+(ing\|ed)/` | 6,648 | 1,428 | 1,028 | 1,149 | 933 |
| ecma `/\b[a-z]+ing\b/` | 4,520 | 1,115 | 910 | 804 | 839 |

Ratios from these means:

| Shape | Auto ÷ kernel interpreter (NativeAOT) | kernel interpreter ÷ generated (NativeAOT) | kernel interpreter ÷ FEC (JIT) |
| --- | ---: | ---: | ---: |
| core alt-captures | 6.6x | 1.42x | 1.26x |
| core alt-prefix-loop | 5.5x | 1.30x | 1.13x |
| core alt-star-tail | 0.94x | 1.01x | 0.96x |
| core log-level | 7.6x | 1.20x | 1.05x |
| core loop-then-alt | 4.7x | 1.31x | 1.22x |
| core wildcard-span | 4.6x | 1.31x | 0.95x |
| ecma ci-alt | 1.2x | 1.32x | 1.17x |
| ecma ci-captures | 2.8x | 1.49x | 1.28x |
| ecma loop-then-alt | 4.7x | 1.39x | 1.23x |
| ecma word-ing | 4.1x | 1.23x | 0.96x |

The JIT kernel interpreter allocated 0 B/op. Under NativeAOT, MemoryDiagnoser reported 0–5 B/op for it and 0–18 B/op for
the existing Auto engines. Those are amortized totals over hundreds of operations, not per-search allocations.

**Precision.** ShortRun's three iterations give wide 99.9% confidence intervals, often 50–250% of the mean, on this
shared host. The 4–8x gaps are several standard deviations apart. Differences under about 1.5x are not resolved by
this run, so the kernel-interpreter-versus-generated and kernel-interpreter-versus-FEC ratios are indicative only. The raw
BenchmarkDotNet output is kept under ignored `artifacts/bdn-kernel/`.

### Reading

- Where the planner lowers a pattern, the interpreter recovers most of the compiled speed without generating code. Under
  NativeAOT it is 4–8x faster than today's Auto on 7 of 10 shapes and within about 1.2–1.5x of `[GeneratedPattern]`.
  On JIT it lands within about 0.95–1.3x of FEC.
- `(a|b)*c` and `/error|warn/i` gain little because their time is in the search prefilter, which every tier shares.
- On these shapes, most of the compiled tier's advantage comes from the plan (fused runs, vectorized scans, start-unit
  dispatch, search prefilters), not from removing dispatch. That leaves little room for a project-owned native-code
  emitter to beat this approach.
- The interpreter is slower under NativeAOT than on JIT, for example 191 vs 125 µs on log-level. The Auto engines show a
  similar gap on several shapes. It is not investigated.

## Follow-ups

Done with the adoption:
- Auto attaches interpreted kernels wherever the planner lowers a UTF-16 pattern, on every runtime, and is the default.
- Interpreted kernels report the Interpreted backend; only generated kernels report Compiled.
- Kernel bytes are charged to `RetainedBytes` within the plan limits.
- Patterns whose own workspace limit cannot hold the kernel stack keep the interpreter alone.
- One-shot conveniences use an interpreter-only workspace.
- The differential suites force the kernel tier against the Interpreted oracle for every flavor, now also on the
  netstandard2.0 asset.

Since then:
- Kernels are planned lazily, on a pattern's first need, so an Auto parse costs what an Interpreted parse does.
- The PCRE2 plan builder resolves classes from ranges instead of evaluating every BMP code unit. Its first use went
  from about 2.2 ms to about 0.18 ms per pattern on the measurements below.

Measured with a console loop (net10.0 JIT, same host as above, informational), parsing 9–14 sample patterns per flavor.
"First use" is parse, then a reusable workspace, then one search:

| Flavor | Interpreted: parse | Auto: parse | Interpreted: first use | Auto: first use |
| --- | ---: | ---: | ---: | ---: |
| RegularCore | ~2.4 µs | ~2.5 µs | ~4.8 µs | ~11.7 µs |
| ECMAScript | ~4 µs | ~4–5 µs | ~58–65 µs | ~100–104 µs |
| PCRE2 | ~96–109 µs | ~96–106 µs | ~190–280 µs | ~175–195 µs |

Before lazy planning, Auto parses cost about 5.7 µs (RegularCore), 30 µs (ECMAScript) and 1.8 ms (PCRE2), and the PCRE2
first use about 2.2 ms. The remaining first-use gap was then ECMAScript planning (about 40 µs) and the kernel stack the
workspace reserves (about 48 KB).

The ECMAScript plan builder then moved to ranges too: sets, the word class and caseless literals fold through a per-table
index of the case mapping (sorted by target, plus a bitmap of the code units it touches) instead of a 64K-entry array per
set. Measured with the same loop on a later, slower host (net10.0 JIT, informational), 16 sample patterns, both trees
built side by side; first use, Auto:

| ECMAScript flags | Interpreted | Auto before | Auto after |
| --- | ---: | ---: | ---: |
| none | ~65 µs, 387 KB | ~96–99 µs, 429 KB | ~73 µs, 396 KB |
| `i` | ~75–80 µs, 388 KB | ~141–152 µs, 500 KB | ~101–103 µs, 407 KB |
| `iu` | ~80–84 µs, 389 KB | ~177–195 µs, 557 KB | ~115–116 µs, 411 KB |

Planning a large folded class (`[^\s]`, or `\p{L}` under `iu`) went from about 190–210 µs to about 25–42 µs warmed.

Still open:
- Re-measure the README tiers (`ReadmeBenchmarks`) and the release manifest with the kernel tier, using longer,
  contention-controlled runs, before publishing numbers in `docs/release/performance.md`.
- Investigate why the interpreter is slower under NativeAOT than on JIT.
- The rest of the ECMAScript first-use gap (about 8–35 µs per pattern): plan analysis, interpreter decoding and the
  kernel stack.
