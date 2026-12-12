using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace GregsEx.Playground;

/// <summary>
/// Interactive regular expression playground running GregsEx and .NET Regex in WebAssembly,
/// with Tint regex syntax colorization, inline match highlighting, and shareable URL state.
/// </summary>
public sealed partial class App : IAsyncDisposable
{
    private const int RunDelayMs = 90;
    private const int HashDelayMs = 400;

    private static readonly string GregsExVersion =
        typeof(RegexPattern).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    private PlaygroundProfile _profile;
    private string _pattern = "";
    private string _input = "";
    private string _replacement = "";
    private PlaygroundView _view;
    private PlaygroundOptions _options = new();
    private PlaygroundGrammar _grammar;
    private string _sampleId = "";
    private bool _showOptions;
    private int _changedOptions;
    private PlaygroundResult? _result;
    private double? _readyMs;
    private string _shareLabel = "Share";
    private string _copyLabel = "Copy";

    private IJSObjectReference? _module;
    private CancellationTokenSource? _pending;
    private CancellationTokenSource? _pendingHash;

    [Inject]
    private IJSRuntime JS { get; set; } = null!;

    private PlaygroundProfileInfo ActiveProfileInfo => PlaygroundOptions.GetProfileInfo(_profile);

    private PlaygroundState State => new()
    {
        Profile = _profile,
        Pattern = _pattern,
        Input = _input,
        Replacement = _replacement,
        View = _view,
        Options = _options,
    };

    private string ReplacementPlaceholder => _profile switch
    {
        PlaygroundProfile.EcmaScript => "$<name>, $1, $&, $$",
        PlaygroundProfile.Pcre2 => "$0, $1, ${name}, $$",
        PlaygroundProfile.XPath => "$0, $1, \\$, \\\\",
        PlaygroundProfile.DotNet => "$0, $1, ${name}, $&, $$",
        _ => "Replacement template",
    };

    private bool CanCopyOutput => _result is { Error: null } && _view switch
    {
        PlaygroundView.Matches => _result.Matches.Count > 0,
        PlaygroundView.Replace => _result.ReplacementOutput is not null,
        PlaygroundView.Split => _result.SplitItems is not null,
        PlaygroundView.Details => true,
        _ => false,
    };

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        _module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/playground.js");
        var state = PlaygroundState.FromHash(await _module.InvokeAsync<string>("readHash"));
        if (state is null)
        {
            Load(PlaygroundSamples.Default.State);
            _sampleId = PlaygroundSamples.Default.Id;
        }
        else
        {
            Load(state);
            _sampleId = PlaygroundSamples.All.FirstOrDefault(s => s.State.ToHash() == state.ToHash())?.Id ?? "";
        }

        _showOptions = _changedOptions > 0 && await _module.InvokeAsync<bool>("isWide");
        RunNow();
        _readyMs = await _module.InvokeAsync<double>("markReady");
        StateHasChanged();
    }

    private void Load(PlaygroundState state)
    {
        _profile = state.Profile;
        _pattern = state.Pattern;
        _input = state.Input;
        _replacement = state.Replacement;
        _view = state.View;
        _options = state.Options;
        _changedOptions = CountChanged(_options);
        _grammar = PlaygroundHighlighter.SelectGrammar(_profile, _options);
    }

    private void RunNow()
    {
        _grammar = PlaygroundHighlighter.SelectGrammar(_profile, _options);
        _result = PlaygroundEngine.Run(_profile, _pattern, _input, _replacement, _options, _view);
    }

    private async Task ScheduleRunAsync(bool custom = true)
    {
        if (custom)
        {
            _sampleId = "";
        }

        _pending?.Cancel();
        var pending = _pending = new CancellationTokenSource();
        try
        {
            await Task.Delay(RunDelayMs, pending.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        RunNow();
        StateHasChanged();
        await ScheduleHashAsync();
    }

    private async Task ScheduleHashAsync()
    {
        _pendingHash?.Cancel();
        var pending = _pendingHash = new CancellationTokenSource();
        try
        {
            await Task.Delay(HashDelayMs, pending.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        if (_module is not null)
        {
            await _module.InvokeVoidAsync("writeHash", State.ToHash());
        }
    }

    private Task OnPatternChanged(string value)
    {
        _pattern = value;
        return ScheduleRunAsync();
    }

    private Task OnInputChanged(string value)
    {
        _input = value;
        return ScheduleRunAsync();
    }

    private Task OnReplacementInput(ChangeEventArgs e)
    {
        _replacement = e.Value?.ToString() ?? "";
        return ScheduleRunAsync();
    }

    private Task ClearInputAsync()
    {
        _input = "";
        return ScheduleRunAsync();
    }

    private async Task OnProfileChanged(ChangeEventArgs e)
    {
        if (!Enum.TryParse<PlaygroundProfile>(e.Value?.ToString(), out var profile))
        {
            return;
        }

        _profile = profile;
        _sampleId = "";
        RunNow();
        await ScheduleHashAsync();
    }

    private async Task OnSampleChanged(ChangeEventArgs e)
    {
        var sample = PlaygroundSamples.All.FirstOrDefault(s => s.Id == e.Value?.ToString());
        if (sample is null)
        {
            return;
        }

        Load(sample.State);
        _sampleId = sample.Id;
        RunNow();
        await ScheduleHashAsync();
    }

    private async Task OnViewChanged(PlaygroundView view)
    {
        _view = view;
        RunNow();
        await ScheduleHashAsync();
    }

    private Task Set(PlaygroundOptions options)
    {
        _options = options;
        _changedOptions = CountChanged(options);
        return ScheduleRunAsync();
    }

    private Task ResetOptions() => Set(new PlaygroundOptions());

    private async Task ShareAsync()
    {
        if (_module is null)
        {
            return;
        }

        await _module.InvokeVoidAsync("writeHash", State.ToHash());
        var url = await _module.InvokeAsync<string>("currentUrl");
        _shareLabel = await _module.InvokeAsync<bool>("copyText", url) ? "Link copied" : "Copy failed";
        StateHasChanged();
        await Task.Delay(1600);
        _shareLabel = "Share";
    }

    private async Task CopyOutputAsync()
    {
        if (_module is null || _result is null)
        {
            return;
        }

        var text = BuildCopyText(_result, _view);
        if (text is null)
        {
            return;
        }

        _copyLabel = await _module.InvokeAsync<bool>("copyText", text) ? "Copied" : "Copy failed";
        StateHasChanged();
        await Task.Delay(1600);
        _copyLabel = "Copy";
    }

    private static string? BuildCopyText(PlaygroundResult result, PlaygroundView view)
    {
        switch (view)
        {
            case PlaygroundView.Replace:
                return result.ReplacementOutput;
            case PlaygroundView.Split when result.SplitItems is not null:
                return string.Join(Environment.NewLine, result.SplitItems);
            case PlaygroundView.Matches when result.Matches.Count > 0:
                {
                    var sb = new StringBuilder();
                    foreach (var m in result.Matches)
                    {
                        sb.Append('#').Append(m.Index).Append(" [").Append(m.Start).Append("..").Append(m.End).Append("] ").AppendLine(m.Value);
                    }

                    return sb.ToString();
                }
            case PlaygroundView.Details:
                return $"Profile: {result.ProfileId}\nData: {result.DataId}\nUnits: {result.InputUnits}\nBackend: {result.ExecutionBackend}\nMatches: {result.Matches.Count}";
            default:
                return null;
        }
    }

    private async Task ToggleThemeAsync()
    {
        if (_module is not null)
        {
            await _module.InvokeAsync<string>("toggleTheme");
        }
    }

    private static string Visualize(string text) => text.Replace("\r", "␍").Replace("\n", "↵").Replace("\t", "⇥");

    private static int CountChanged(PlaygroundOptions o)
    {
        var d = new PlaygroundOptions();
        bool[] changed =
        [
            o.FindAll != d.FindAll, o.ExecutionMode != d.ExecutionMode, o.UnicodeVersion != d.UnicodeVersion,
            o.MaxMatches != d.MaxMatches, o.MaxWork != d.MaxWork,
            o.EcmaGlobal != d.EcmaGlobal, o.EcmaIgnoreCase != d.EcmaIgnoreCase, o.EcmaMultiline != d.EcmaMultiline,
            o.EcmaDotAll != d.EcmaDotAll, o.EcmaUnicode != d.EcmaUnicode, o.EcmaUnicodeSets != d.EcmaUnicodeSets,
            o.EcmaSticky != d.EcmaSticky, o.EcmaHasIndices != d.EcmaHasIndices,
            o.Pcre2Utf8 != d.Pcre2Utf8, o.Pcre2Utf != d.Pcre2Utf, o.Pcre2Ucp != d.Pcre2Ucp,
            o.Pcre2Caseless != d.Pcre2Caseless, o.Pcre2Multiline != d.Pcre2Multiline, o.Pcre2DotAll != d.Pcre2DotAll,
            o.Pcre2Extended != d.Pcre2Extended, o.Pcre2ExtendedMore != d.Pcre2ExtendedMore, o.Pcre2Ungreedy != d.Pcre2Ungreedy,
            o.Pcre2DupNames != d.Pcre2DupNames, o.Pcre2Anchored != d.Pcre2Anchored, o.Pcre2EndAnchored != d.Pcre2EndAnchored,
            o.Pcre2NoAutoCapture != d.Pcre2NoAutoCapture, o.Pcre2PartialSoft != d.Pcre2PartialSoft, o.Pcre2PartialHard != d.Pcre2PartialHard,
            o.OnigIgnoreCase != d.OnigIgnoreCase, o.OnigMultiline != d.OnigMultiline, o.OnigExtended != d.OnigExtended,
            o.OnigCaptureGroup != d.OnigCaptureGroup, o.OnigDontCaptureGroup != d.OnigDontCaptureGroup,
            o.XsdUtf8 != d.XsdUtf8,
            o.XPathDotAll != d.XPathDotAll, o.XPathMultiline != d.XPathMultiline, o.XPathIgnoreCase != d.XPathIgnoreCase,
            o.XPathIgnoreWhitespace != d.XPathIgnoreWhitespace, o.XPathQuote != d.XPathQuote,
            o.PosixIgnoreCase != d.PosixIgnoreCase, o.PosixNewline != d.PosixNewline, o.PosixNoSub != d.PosixNoSub,
            o.PosixNotBol != d.PosixNotBol, o.PosixNotEol != d.PosixNotEol,
            o.RegularCoreMode != d.RegularCoreMode, o.RegularCoreDotAll != d.RegularCoreDotAll, o.RegularCoreUtf8 != d.RegularCoreUtf8,
            o.DotNetIgnoreCase != d.DotNetIgnoreCase, o.DotNetMultiline != d.DotNetMultiline, o.DotNetSingleline != d.DotNetSingleline,
            o.DotNetIgnorePatternWhitespace != d.DotNetIgnorePatternWhitespace, o.DotNetExplicitCapture != d.DotNetExplicitCapture,
            o.DotNetRightToLeft != d.DotNetRightToLeft, o.DotNetCultureInvariant != d.DotNetCultureInvariant,
            o.DotNetEcmaScript != d.DotNetEcmaScript, o.DotNetNonBacktracking != d.DotNetNonBacktracking,
        ];
        return changed.Count(c => c);
    }

    private static bool IsChecked(ChangeEventArgs e) => e.Value is true || (e.Value is string s && bool.TryParse(s, out var b) && b);

    private static T Parse<T>(ChangeEventArgs e) where T : struct, Enum =>
        Enum.TryParse<T>(e.Value?.ToString(), out var value) ? value : default;

    private static int ToInt(ChangeEventArgs e, int fallback) =>
        int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : fallback;

    private static long ToLong(ChangeEventArgs e, long fallback) =>
        long.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : fallback;

    private static string Ms(TimeSpan time) =>
        time.TotalMilliseconds.ToString(time.TotalMilliseconds < 10 ? "0.00" : "0", CultureInfo.InvariantCulture) + " ms";

    public async ValueTask DisposeAsync()
    {
        _pending?.Cancel();
        _pendingHash?.Cancel();
        if (_module is not null)
        {
            await _module.DisposeAsync();
        }
    }
}
