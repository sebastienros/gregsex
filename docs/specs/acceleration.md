# Acceleration and backend contracts

Accelerators preserve each profile's admitted language, captures, diagnostics,
and resource behavior. They change execution strategy, not semantics.

## Modes and backend reporting

| Mode | Selection |
| --- | --- |
| `Interpreted` | Reference flavor executors, without semantic accelerators |
| `Auto` (default) | Eligible literal, one-pass, bounded-backtracking, lazy-DFA, and table strategies; interpreted kernels over the lowered plan |

`RegexExecutionBackend` has two values. Every run-time tier, interpreted kernels
included, reports `Interpreted`: no code is generated at run time. Only
source-generated kernels report `Compiled`.
Internal `AcceleratorKind` identifies the selected strategy for tests.

`IAcceleratedExecutor : IRegularExecutor` exposes `Kind` and `Reference`.
`AcceleratorAdmission` and `AcceleratorFallbackReason` record eligibility,
retained storage, and rejection reasons. Known ineligibility is not an error.

Accelerated scans charge through `AcceleratorWork.TryReserveScan` in chunks of
at most `ScanChunkUnits` (1024), polling cancellation and deadlines. All work
uses the original `RunState`. Cache exhaustion or unsupported context can retry
the original input/start/operation on `Reference` without resetting its budget.
Limits, cancellation, timeouts, capacity failures, and invalid input never become
`NoMatch`. Test forced acceleration, reference execution, fallback, and limits.

## Kernel tier

The [kernel tiers](compilation.md) share one plan and one `CoreKernel` contract.
`KernelPlanner` lowers eligible UTF-16 programs to a `CoreKernelPlan` within
`LoweringLimits` (8192 nodes, nesting 64, an estimated kernel size of 256 KiB);
a declined plan is known ineligibility, never an error. Auto plans on a
pattern's first need and attaches `CoreKernelInterpreter` kernels for a lowered
plan; the source generator emits
the same plan as C#. Kernel implementation lives in `Execution/Compiled/` and the
public binding (`WithGeneratedKernels`) in `Public/Kernels/`.

The kernel executors keep admission, validation, budgets, cancellation,
deadlines and output publication; the kernel is a pure function of its span
arguments. Kernel work is charged in place of the interpreter's, bounded per
search by a step allowance proportional to the subject; an exhausted allowance,
a stack overflow, an unmodelled subject, or a workspace without the kernel stack
re-enters the interpreter with the original budget. Interpreted-kernel
construction failures other than known ineligibility are defects and propagate.

`Utf16SearchKernel` and `ByteSearchKernel` use direct `ReadOnlySpan<char|byte>`,
`startAt`, `SearchOperation`, `ref RunState`, `Span<RegexCapture>`, and
`out RegexMatchRange` parameters. No DynamicInvoke, object-array dispatch,
boxing, input copies, or captured subject/workspace is permitted. Closures retain
immutable plan data only.

Differential tests force the kernel tier for every flavor and compare it with
the Interpreted reference, including step budgets, cancellation, deadlines,
capacity and steady-state allocation. Every opcode needs coverage in both the
interpreter and the emitter's output.

## Measurement

[release-manifest.json](../benchmarks/release-manifest.json) pins deterministic
corpora, cohorts, comparators, host metadata, and per-case thresholds. A candidate
wins only below `min(0.90, 1 - 2 * noise)` and regresses above
`max(1.05, 1 + 2 * noise)`, using baseline relative dispersion for that case and
cohort. Results between those bounds are informational.

Use BenchmarkDotNet with `MemoryDiagnoser` and `ShortRunJob`. Compare equivalent
operations against the interpreted baseline, BCL interpreted/compiled/generated
variants on the shared ECMAScript subset.
Missing comparators are gaps, not fabricated results. Measure kernel
construction, first use, warmed execution, and retained memory separately.
