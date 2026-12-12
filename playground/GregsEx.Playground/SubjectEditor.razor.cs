using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace GregsEx.Playground;

/// <summary>Custom test input editor with live inline match highlighting underneath the textarea.</summary>
public sealed partial class SubjectEditor
{
    private ElementReference _root;
    private string _value = "";
    private string _html = "";

    [Inject]
    private IJSRuntime JS { get; set; } = null!;

    [Parameter]
    public string Value { get; set; } = "";

    [Parameter]
    public EventCallback<string> ValueChanged { get; set; }

    [Parameter]
    public IReadOnlyList<PlaygroundMatch> Matches { get; set; } = [];

    [Parameter]
    public string? Label { get; set; }

    protected override void OnParametersSet()
    {
        _value = Value;
        _html = PlaygroundHighlighter.HighlightSubject(_value, Matches, overlay: true);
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
        _html = PlaygroundHighlighter.HighlightSubject(_value, [], overlay: true);
        return ValueChanged.InvokeAsync(_value);
    }
}
