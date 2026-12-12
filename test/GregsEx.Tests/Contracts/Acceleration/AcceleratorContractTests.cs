using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using GregsEx.Contracts;
using GregsEx.Contracts.Acceleration;
using Xunit;

namespace GregsEx.Tests.Contracts.Acceleration;

public sealed class AcceleratorContractTests
{
    [Fact]
    public void InterpretedModeIsTheAcceleratorFreeReference()
    {
        Assert.Equal(AcceleratorSwitches.None, ExecutionModePolicy.SwitchesFor(RegexExecutionMode.Interpreted));
        var auto = ExecutionModePolicy.SwitchesFor(RegexExecutionMode.Auto);
        Assert.Equal(AcceleratorSwitches.Semantic, auto & AcceleratorSwitches.Semantic);
        Assert.True(auto.HasFlag(AcceleratorSwitches.Kernels));
    }

    [Fact]
    public void AutoIsTheDefaultExecutionMode()
    {
        Assert.Equal(RegexExecutionMode.Auto, new RegexCompileOptions().ExecutionMode);
        Assert.Equal(RegexExecutionMode.Auto, new Pcre2CompileOptions().ExecutionMode);
        Assert.Equal(RegexExecutionMode.Auto, new OnigurumaCompileOptions().ExecutionMode);
        Assert.Equal(RegexExecutionMode.Auto, OnigurumaCompileOptions.TextMate.ExecutionMode);
    }

    [Fact]
    public void OnlyGeneratedKernelsReportTheCompiledBackend()
    {
        foreach (var kind in Enum.GetValues<AcceleratorKind>())
        {
            Assert.Equal(kind == AcceleratorKind.Compiled ? RegexExecutionBackend.Compiled : RegexExecutionBackend.Interpreted,
                ExecutionModePolicy.BackendFor(kind));
        }
    }

    // No runtime code generation remains: no public member needs dynamic code or unreferenced code, and there is no
    // Compile() to call.
    [Fact]
    public void NoPublicMemberRequiresDynamicOrUnreferencedCode()
    {
        foreach (var type in typeof(RegexPattern).Assembly.GetExportedTypes())
        {
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                Assert.Null(member.GetCustomAttribute<RequiresDynamicCodeAttribute>());
                Assert.Null(member.GetCustomAttribute<RequiresUnreferencedCodeAttribute>());
            }
        }

        Assert.Null(typeof(RegexPattern).GetMethod("Compile", Type.EmptyTypes));
        Assert.Null(typeof(OnigurumaPattern).GetMethod("Compile", Type.EmptyTypes));
    }

    [Fact]
    public void SpanKernelDelegatesTakeSpansByValueAndRunStateByReference()
    {
        foreach (var (type, unit) in new[] { (typeof(Utf16SearchKernel), typeof(char)), (typeof(ByteSearchKernel), typeof(byte)) })
        {
            var parameters = type.GetMethod("Invoke")!.GetParameters();
            Assert.Equal(typeof(ReadOnlySpan<>).MakeGenericType(unit), parameters[0].ParameterType);
            Assert.True(parameters[3].ParameterType.IsByRef);
            Assert.Equal(typeof(RunState), parameters[3].ParameterType.GetElementType());
            Assert.True(parameters[5].IsOut);
            Assert.DoesNotContain(parameters, p => p.ParameterType == typeof(object) || p.ParameterType == typeof(object[]));
        }
        Assert.True(LoweringLimits.Default.IsValid);
        Assert.False(default(LoweringLimits).IsValid);
    }

    // Runtime code generation is gone: no FastExpressionCompiler source, reference, binary or notice remains.
    [Fact]
    public void NoFastExpressionCompilerIsShipped()
    {
        var assembly = typeof(RegexPattern).Assembly;
        Assert.DoesNotContain(assembly.GetTypes(), t => t.Namespace?.StartsWith("FastExpressionCompiler", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith("FastExpressionCompiler", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(AppContext.BaseDirectory, "FastExpressionCompiler*.dll"));
        Assert.DoesNotContain("FastExpressionCompiler", File.ReadAllText(RepositoryFile("Directory.Packages.props")));
        Assert.DoesNotContain("FastExpressionCompiler", File.ReadAllText(RepositoryFile("src/GregsEx/GregsEx.csproj")));
    }

    [Fact]
    public void ThirdPartyNoticeIsPacked()
    {
        var notice = File.ReadAllText(RepositoryFile("THIRD-PARTY-NOTICES.txt"));
        Assert.DoesNotContain("FastExpressionCompiler", notice);
        Assert.Contains("Oniguruma 6.9.10", notice);
        Assert.Contains("THIRD-PARTY-NOTICES.txt", File.ReadAllText(RepositoryFile("src/GregsEx/GregsEx.csproj")));
    }

    [Fact]
    public void ScanChargesAreChunkedAndNeverExceedTheWindow()
    {
        var state = new RunState(new([], [], []), new(5000));
        Assert.Equal(AcceleratorWork.ScanChunkUnits, AcceleratorWork.TryReserveScan(ref state, 100_000, 0));
        Assert.Equal(10, AcceleratorWork.TryReserveScan(ref state, 10, 1024));
        Assert.Equal(0, AcceleratorWork.TryReserveScan(ref state, 0, 1034));
        Assert.Equal(AcceleratorWork.ScanChunkUnits + 10, state.Budget.WorkConsumed);
    }

    [Fact]
    public void ScanLimitIsReportedNeverTurnedIntoAnEmptyWindow()
    {
        var state = new RunState(new([], [], []), new(100));
        Assert.Equal(-1, AcceleratorWork.TryReserveScan(ref state, 1 << 20, 7));
        Assert.Equal(RegexExecutionFailureCode.WorkLimitExceeded, state.Failure.Code);
        Assert.Equal(7, state.Failure.Offset);
    }

    [Fact]
    public void ReleaseManifestPinsCasesCohortsHostPolicyAndThresholds()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(RepositoryFile("docs/benchmarks/release-manifest.json")));
        var root = document.RootElement;
        Assert.Equal("1.0", root.GetProperty("schema_version").GetString());
        var cases = root.GetProperty("cases").EnumerateArray().ToArray();
        var ids = cases.Select(c => c.GetProperty("id").GetString()!).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        var categories = cases.Select(c => c.GetProperty("category").GetString()!).ToHashSet();
        foreach (var required in new[] { "literal", "alternation", "anchored", "captures", "classes-unicode", "backtracking-prone", "pathological", "large-input" })
        {
            Assert.Contains(required, categories);
        }

        var profiles = cases.SelectMany(c => c.GetProperty("profiles").EnumerateArray().Select(p => p.GetString()!)).ToHashSet();
        foreach (var required in new[] { "RegularCore", "ECMAScript", "POSIX", "PCRE2" })
        {
            Assert.Contains(required, profiles);
        }

        var thresholds = root.GetProperty("thresholds");
        Assert.True(thresholds.GetProperty("win_ratio").GetDouble() < 1.0);
        Assert.True(thresholds.GetProperty("regression_ratio").GetDouble() > 1.0);
        Assert.True(thresholds.GetProperty("noise_multiplier").GetDouble() >= 1.0);
        Assert.Contains(root.GetProperty("comparators").EnumerateArray().Select(c => c.GetProperty("id").GetString()), id => id == "bcl-sourcegen");
        Assert.Equal("osx-arm64", root.GetProperty("host_policy").GetProperty("local_rid").GetString());
    }

    internal static string RepositoryFile(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GregsEx.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Repository root not found."), relative);
    }
}
