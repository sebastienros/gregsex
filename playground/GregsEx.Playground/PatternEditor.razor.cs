using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace GregsEx.Playground;

/// <summary>Regex pattern editor colorized live with Tint's TextMate regex grammars.</summary>
public sealed partial class PatternEditor
{
    private ElementReference _root;
    private string _value = "";
    private string _html = "";
    private PlaygroundGrammar? _highlightedGrammar;
    private string? _highlightedValue;

    [Inject]
    private PlaygroundHighlighter Highlighter { get; set; } = null!;

    [Inject]
    private IJSRuntime JS { get; set; } = null!;

    [Parameter]
    public string Value { get; set; } = "";

    [Parameter]
    public EventCallback<string> ValueChanged { get; set; }

    [Parameter]
    public PlaygroundGrammar Grammar { get; set; }

    [Parameter]
    public string? Label { get; set; }

    protected override void OnParametersSet()
    {
        _value = Value;
        Highlight();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/playground.js");
            await module.InvokeVoidAsync("attachEditor", _root);
        }
    }

    private Task OnInputAsync(ChangeEventArgs e)
    {
        _value = e.Value?.ToString() ?? "";
        Highlight();
        return ValueChanged.InvokeAsync(_value);
    }

    private void Highlight()
    {
        if (_value == _highlightedValue && Grammar == _highlightedGrammar)
        {
            return;
        }

        _html = Highlighter.HighlightPattern(_value, Grammar);
        _highlightedValue = _value;
        _highlightedGrammar = Grammar;
    }
}
