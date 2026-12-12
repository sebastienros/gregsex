namespace GregsEx.Playground;

/// <summary>Structured compile or execution diagnostic shown in the playground.</summary>
public sealed record PlaygroundDiagnostic(
    string Kind,
    string Code,
    string Message,
    int? Offset = null,
    int? Length = null,
    string? LocationUnit = null);

/// <summary>One capture group inside a match.</summary>
public sealed record PlaygroundGroup(
    int Number,
    string? Name,
    bool Participated,
    int Start,
    int End,
    int Length,
    string Value);

/// <summary>One match found in the input.</summary>
public sealed record PlaygroundMatch(
    int Index,
    int Start,
    int End,
    int Length,
    int CharStart,
    int CharEnd,
    string Value,
    IReadOnlyList<PlaygroundGroup> Groups,
    bool IsPartial = false,
    string? Mark = null,
    bool IsReversed = false);

/// <summary>One node from XPath AnalyzeString.</summary>
public sealed record PlaygroundAnalyzeItem(
    string Kind,
    int Depth,
    int GroupNumber,
    int Start,
    int Length,
    string Text);

/// <summary>Complete output of running a pattern against an input in a profile.</summary>
public sealed record PlaygroundResult
{
    public PlaygroundProfile Profile { get; init; }
    public string ProfileId { get; init; } = "";
    public string DataId { get; init; } = "";
    public string InputUnits { get; init; } = "UTF-16 code units";
    public string ExecutionBackend { get; init; } = "";
    public int GroupCount { get; init; }
    public IReadOnlyList<string> NamedGroups { get; init; } = [];
    public IReadOnlyList<PlaygroundMatch> Matches { get; init; } = [];
    public bool Truncated { get; init; }
    public string? ReplacementOutput { get; init; }
    public string? ReplacementNote { get; init; }
    public IReadOnlyList<string>? SplitItems { get; init; }
    public string? SplitNote { get; init; }
    public IReadOnlyList<PlaygroundAnalyzeItem>? AnalyzeItems { get; init; }
    public PlaygroundDiagnostic? Error { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
    public TimeSpan CompileTime { get; init; }
    public TimeSpan MatchTime { get; init; }
    public long? WorkConsumed { get; init; }
}
