# Kernels inside one library

Ship one GregsEx NuGet package with one runtime assembly, `GregsEx.dll`. GregsEx
generates no code at run time: no IL, no expression trees and no machine code.
The fast tier is the kernel plan, run by an interpreter shipped in the assembly
or written as C# by the optional build-time source generator. Ordinary use never
needs the generator.

## Tiers

| Tier | Selected by | Code generated | `ExecutionBackend` |
| --- | --- | --- | --- |
| Reference flavor executors | `Interpreted` | none | Interpreted |
| Semantic accelerators | `Auto` (the default) | none | Interpreted |
| Interpreted kernels over the lowered plan | `Auto`, where the planner lowers the pattern | none | Interpreted |
| Generated kernels | `[GeneratedPattern]`, or `WithGeneratedKernels` | C# at build time | Compiled |

`ExecutionBackend` reports Compiled only for generated kernels: interpreted
kernels generate nothing, as `ExecutionModePolicy` requires of every
non-generated tier.

## Public boundary

`Parse`, `TryParse`, workspace creation and matching are NativeAOT- and
trim-safe in every mode, on every target including netstandard2.0. No public
member carries `RequiresDynamicCode` or `RequiresUnreferencedCode`, and there
is no `Compile()` and no feature switch: the behaviour is the same on JIT,
NativeAOT, trimmed applications and .NET Framework. `RegexExecutionMode` keeps
`Interpreted` (the reference, without accelerators: the differential oracle) and
`Auto` (the default). `Pcre2CompileOptions` and `OnigurumaCompileOptions`
default to Auto as well.

## The kernel tier

The kernel planner (`KernelPlanner` over `SourcePlanner` and the flavor plan
builders) lowers eligible UTF-16 programs to a `CoreKernelPlan`. Ineligibility
is not an error: POSIX (leftmost-longest), byte inputs, constructs a flavor's
plan builder does not model, plans over the lowering limits, and patterns a
direct accelerated plan already serves keep the flavor executor and its
accelerators.

Auto plans and attaches interpreted kernels (`CoreKernelInterpreter`) on a
pattern's first need, not at parse: the first capacity query or search of a
reusable workspace, or the first `RetainedBytes` query. Parsing in Auto costs
what parsing in Interpreted does, and a pattern that is never searched (a
grammar rule a scanner never reaches, say) never pays for planning. Planning is
deterministic and published once; concurrent first uses agree on one executor.
The pattern gets kernels when:

- the planner lowers the pattern;
- their estimated retained bytes fit what `MaxPlanBytes` and
  `MaxCompileMemoryBytes` leave after the plan, and are charged to
  `RetainedBytes`;
- the pattern's own `MaxWorkspaceBytes` can hold a boolean workspace together
  with the kernels' backtrack stack, since kernels that could never run would
  only make workspaces the interpreter fits in fail.

Otherwise the pattern keeps its interpreter. Interpreter construction failures
other than these known ineligibilities are defects and propagate; they are never
turned into a silent fallback.

The kernel executors (one per flavor family) own admission, validation, budgets,
cancellation, deadlines and output; the kernel is a pure function of its span
arguments. Each search the kernel does not model re-enters the flavor
interpreter unchanged:

- subjects with surrogates where the plan does not model them;
- searches whose workspace lacks the kernel stack;
- exhausted step allowances (abandoned backtracking) and stack overflow.

The required workspace capacity of a pattern with kernels includes the kernel
stack (3 × 4096 ints of scratch). One-shot conveniences (`RegexPattern.IsMatch`,
`XsdFunctions.IsValid`, `OnigurumaPattern.IsMatch`) create an interpreter-only
workspace instead and never plan: a stack allocated for one search costs more
than the kernel saves on it. Binding generated kernels plans from the flavor
executor and never plans interpreted ones.

Planning must stay cheap enough to run at a pattern's first use. Plan builders
resolve classes from ranges, not by evaluating every code unit: the PCRE2
builder evaluates the interpreter's predicates only on the code units the
character tables cover, the code points with case partners and the Turkish i
forms, caches the ranges of each Unicode property and of the UCP word set once
per process, and combines class items with set algebra. The ECMAScript builder
folds a set through an index of the case mapping built once per case table: the
mappings sorted by target, walked forward over the set's ranges, and a bitmap of
the code units the mapping touches, so folding costs the set's ranges and the
mappings they reach rather than the BMP. Each builder's reference path, which
evaluates every BMP code unit, must give the same plan.

Interpreted and generated kernels implement one `CoreKernel` contract: the same
result codes, work counts, capture slots and backtrack-stack encoding.
`KernelEmitter` writes as C# what `CoreKernelInterpreter` interprets, so the two
must change together. `WithGeneratedKernels` replaces the interpreted kernels
with generated ones; when the fingerprint names a different plan (a
generator/library revision mismatch), the pattern is returned unchanged.

## Trimming and verification

Keep `IsAotCompatible=true`; published consumers, not that property alone,
establish deployment compatibility. The NativeAOT and trimmed smoke consumers
exercise Auto's interpreted kernels and generated kernels for every flavor that
has them. Inspect packages for the absence of build assets, compiler
dependencies and stale license notices.

Differential suites force the kernel tier (the internal
`WithInterpretedKernels`) against the Interpreted oracle for every flavor, and
assert the work-limit, cancellation, deadline, capacity and allocation
contracts of the kernel executors. Measure kernel construction, warmed matching,
allocations, retained memory and the one-shot path separately; see
[performance.md](performance.md).

## Kernel emission for other generators

`GregsEx.Generator.dll` has two supported public types, both versioned with the
library: `GregsEx.Generator.PatternGenerator` and
`GregsEx.SourceGeneration.KernelSource`. `KernelSource.TryEmit(pattern,
OnigurumaOptions, plainClassName, captureClassName, OnigurumaCompileOptions?)`
plans a pattern exactly as `WithGeneratedKernels` does when it recomputes the
fingerprint, and returns `Succeeded` with the fingerprint, the group count and
the C# source of the plain and capture kernel classes (the capture class is null
for a pattern without capture groups), `Declined` with the planner's reason, or
`Invalid` with the parse diagnostic. The emitted classes are what
`[GeneratedPattern]` emits; the caller places them in the consumer, binds them
with `WithGeneratedKernels`, and parses the pattern with the same options and
compile limits (`OnigurumaCompileOptions.TextMate` for grammar-sized ones). The caller also decides, as `PatternGenerator` does, that the
consumer targets .NET 8 or later before emitting kernels. Its purpose is a
third-party Roslyn generator (a TextMate grammar generator, say) that cannot
use `[GeneratedPattern]` because generators never see each other's output; it
loads the consumer's own `GregsEx.Generator.dll` at build time so the emitting
and running revisions always agree. The internal `SourcePlanner`,
`KernelEmitter` and `CoreKernelPlan` remain internal.

Oniguruma patterns follow the same tiers: `OnigurumaCompileOptions.ExecutionMode`
(Auto by default) attaches interpreted kernels on the first kernel search, generated kernels
replace them through `WithGeneratedKernels`, and the matcher owns every case the
kernel does not model; see [oniguruma.md](oniguruma.md).

Acceptance IDs ARCH-01, API-06, PERF-001/015, and VERIFY-04/05 cover these
requirements.
