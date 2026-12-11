using GregsEx.Execution.Compiled;
using Xunit;

namespace GregsEx.Tests.Execution.Compiled;

// Auto plans its interpreted kernels on first need (a reusable workspace's capacity or search, or RetainedBytes), never at
// parse, never for a one-shot convenience, and exactly once however many threads need them first.
public class LazyKernelPlanningTests
{
    private const string Pattern = "(ERROR|WARN) ([a-z]+)";
    private const string Text = "xx ERROR failed WARN slow";

    public static IEnumerable<TheoryDataRow<string>> Flavors() => [new("core"), new("ecma"), new("pcre2"), new("xsd")];

    private static RegexPattern Auto(string flavor) => RegexPattern.Parse(flavor == "ecma" ? "(ERROR|WARN) ([a-z]+)(?=\\s)" : Pattern, flavor switch
    {
        "core" => new RegularCoreProfile(),
        "ecma" => new EcmaScriptProfile(),
        "pcre2" => new Pcre2Profile(),
        _ => new XsdProfile(),
    });

    [Theory]
    [MemberData(nameof(Flavors))]
    public void ParsingAndOneShotSearchesDoNotPlan(string flavor)
    {
        var pattern = Auto(flavor);
        Assert.False(pattern.KernelsPlanned);
        Assert.Equal(RegexExecutionBackend.Interpreted, pattern.ExecutionBackend);
        _ = pattern.GroupCount;
        _ = pattern.Profile;
        pattern.IsMatch(flavor == "xsd" ? "ERROR failed" : Text);
        Assert.False(pattern.KernelsPlanned);
    }

    [Theory]
    [MemberData(nameof(Flavors))]
    public void AReusableWorkspacePlansOnceAndRetainedBytesFollow(string flavor)
    {
        var pattern = Auto(flavor);
        var interpreted = RegexPattern.Parse(flavor == "ecma" ? "(ERROR|WARN) ([a-z]+)(?=\\s)" : Pattern, pattern.Profile,
            new RegexCompileOptions(executionMode: RegexExecutionMode.Interpreted));
        using var workspace = pattern.CreateWorkspace();
        Assert.True(pattern.KernelsPlanned);
        Assert.True(pattern.HasKernels);
        var executor = pattern.Executor;
        Assert.Same(executor, pattern.Executor);
        Assert.True(pattern.RetainedBytes > interpreted.RetainedBytes);
        Assert.Equal(pattern.RetainedBytes, pattern.RetainedBytes);

        var oracle = interpreted.CreateWorkspace();
        var subject = flavor == "xsd" ? "ERROR failed" : Text;
        Assert.Equal(oracle.Find(subject, 0, out var expected), workspace.Find(subject, 0, out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void RetainedBytesPlansTheKernels()
    {
        var pattern = Auto("core");
        var retained = pattern.RetainedBytes;
        Assert.True(pattern.KernelsPlanned);
        Assert.Equal(retained, pattern.RetainedBytes);
    }

    [Fact]
    public async Task ConcurrentFirstUsesAgreeOnOneExecutor()
    {
        for (var round = 0; round < 20; round++)
        {
            var pattern = Auto("pcre2");
            using var start = new ManualResetEventSlim();
            var tasks = Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(() =>
            {
                start.Wait();
                using var workspace = pattern.CreateWorkspace();
                Assert.Equal(RegexSearchStatus.Match, workspace.Find(Text, 0, out var range));
                Assert.Equal(new RegexMatchRange(3, 12), range);
                return pattern.Executor;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            start.Set();
            var executors = await Task.WhenAll(tasks);
            Assert.All(executors, e => Assert.Same(executors[0], e));
            Assert.IsAssignableFrom<IKernelExecutor>(executors[0]);
        }
    }

    [Fact]
    public void GeneratedKernelBindingDoesNotPlanInterpretedKernels()
    {
        var pattern = Auto("core");
        // A fingerprint that names no plan: the binding plans from the flavor executor and returns the pattern unchanged.
        Assert.Same(pattern, pattern.WithGeneratedKernels(0, (_, _, _, _, _, ref _, ref _) => 0, (_, _, _, _, _, ref _, ref _) => 0));
        Assert.False(pattern.KernelsPlanned);
    }

    [Fact]
    public void OnigurumaPlansOnFirstKernelSearchOnly()
    {
        var pattern = OnigurumaPattern.Parse(Pattern);
        Assert.False(pattern.KernelsPlanned);
        Assert.True(pattern.IsMatch(Text));
        Assert.False(pattern.KernelsPlanned);
        var workspace = pattern.CreateWorkspace();
        Assert.Equal(RegexSearchStatus.Match, workspace.IsMatch(Text));
        Assert.True(pattern.KernelsPlanned);
        Assert.True(pattern.HasKernels);
    }
}
