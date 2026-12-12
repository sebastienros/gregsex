using System.Net;
using System.Text;
using Tint;
using Tint.Grammars;
using Tint.Themes;

namespace GregsEx.Playground;

/// <summary>The regex grammar used by Tint to colorize patterns.</summary>
public enum PlaygroundGrammar
{
    /// <summary>VS Code JavaScript regular expression grammar (source.js.regexp).</summary>
    JavaScriptRegexp,

    /// <summary>MagicPython regular expression grammar (source.regexp.python), with verbose comments and extended constructs.</summary>
    PythonRegexp,
}

/// <summary>
/// Colors regular expression patterns with Tint (VS Code TextMate grammars compiled to .NET, powered by GregsEx),
/// writing Light+ colors inline and Dark+ colors as CSS variables (<c>--tint-dark</c>). Also produces safe inline HTML
/// for match highlighting over the test input. Not thread-safe.
/// </summary>
public sealed class PlaygroundHighlighter
{
    private readonly GrammarRegistry _registry = new();
    private readonly Theme _light = Theme.FromSource(TintThemes.LightPlus);
    private readonly Theme _dark = Theme.FromSource(TintThemes.DarkPlus);
    private readonly Dictionary<PlaygroundGrammar, Highlighter> _highlighters = [];

    /// <summary>Creates the highlighter. Only the two regex grammars referenced here are kept by the trimmer.</summary>
    public PlaygroundHighlighter()
    {
        _registry.Add(TintGrammars.JavaScriptRegexp, TintGrammars.PythonRegexp);
    }

    /// <summary>Selects the Tint regex grammar best suited for the active profile and options.</summary>
    public static PlaygroundGrammar SelectGrammar(PlaygroundProfile profile, PlaygroundOptions options) => profile switch
    {
        PlaygroundProfile.Pcre2 or PlaygroundProfile.Oniguruma => PlaygroundGrammar.PythonRegexp,
        PlaygroundProfile.XPath when options.XPathIgnoreWhitespace => PlaygroundGrammar.PythonRegexp,
        PlaygroundProfile.DotNet when options.DotNetIgnorePatternWhitespace => PlaygroundGrammar.PythonRegexp,
        _ => PlaygroundGrammar.JavaScriptRegexp,
    };

    /// <summary>Highlights a regex pattern into Tint HTML (<c>pre.tint</c> with one <c>span.line</c> per line).</summary>
    public string HighlightPattern(string pattern, PlaygroundGrammar grammar)
    {
        if (!_highlighters.TryGetValue(grammar, out var highlighter))
        {
            _highlighters[grammar] = highlighter = _registry.CreateHighlighter(Grammar(grammar).ScopeName, light: _light, dark: _dark);
        }

        // Preserve trailing empty line height to keep overlay textarea aligned.
        var text = pattern.EndsWith('\n') ? pattern + " " : pattern;
        return highlighter.ToHtml(text);
    }

    /// <summary>The scopes included by <paramref name="grammar"/> that are not registered.</summary>
    public IReadOnlyCollection<string> GetMissingGrammars(PlaygroundGrammar grammar) =>
        _registry.GetMissingGrammars(Grammar(grammar).ScopeName);

    /// <summary>
    /// Renders <paramref name="input"/> as HTML with alternating match highlights, zero-width match markers,
    /// and a trailing space when ending with a newline so an overlay textarea stays aligned.
    /// </summary>
    public static string HighlightSubject(string input, IReadOnlyList<PlaygroundMatch> matches, bool overlay = true)
    {
        var sb = new StringBuilder(input.Length + matches.Count * 48 + 32);
        sb.Append("<pre class=\"subject-pre\"><code>");

        if (matches.Count == 0)
        {
            AppendEncoded(sb, input);
        }
        else
        {
            // Sort by CharStart, CharEnd to handle right-to-left (.NET) or reversed (PCRE2 \K) ranges safely.
            var ordered = matches
                .Select((m, i) => (Match: m, Palette: i % 4))
                .OrderBy(x => Math.Min(x.Match.CharStart, x.Match.CharEnd))
                .ThenBy(x => Math.Max(x.Match.CharStart, x.Match.CharEnd))
                .ToList();

            var cursor = 0;
            foreach (var (match, palette) in ordered)
            {
                var start = Math.Clamp(Math.Min(match.CharStart, match.CharEnd), 0, input.Length);
                var end = Math.Clamp(Math.Max(match.CharStart, match.CharEnd), start, input.Length);

                if (start < cursor)
                {
                    continue;
                }

                if (start > cursor)
                {
                    AppendEncoded(sb, input.AsSpan(cursor, start - cursor));
                }

                var tooltip = BuildTooltip(match);
                if (start == end)
                {
                    sb.Append("<span class=\"m-zero\" title=\"");
                    sb.Append(WebUtility.HtmlEncode(tooltip));
                    sb.Append("\"></span>");
                }
                else
                {
                    var partialClass = match.IsPartial ? " m-partial" : "";
                    sb.Append("<mark class=\"m m-");
                    sb.Append(palette);
                    sb.Append(partialClass);
                    sb.Append("\" title=\"");
                    sb.Append(WebUtility.HtmlEncode(tooltip));
                    sb.Append("\">");
                    AppendEncoded(sb, input.AsSpan(start, end - start));
                    sb.Append("</mark>");
                }

                cursor = end;
            }

            if (cursor < input.Length)
            {
                AppendEncoded(sb, input.AsSpan(cursor));
            }
        }

        if (overlay && input.EndsWith('\n'))
        {
            sb.Append(' ');
        }

        sb.Append("</code></pre>");
        return sb.ToString();
    }

    private static string BuildTooltip(PlaygroundMatch match)
    {
        var label = match.IsPartial ? $"Partial match #{match.Index}" : $"Match #{match.Index}";
        var range = $"[{match.Start}..{match.End}] (len {match.Length})";
        return match.Mark is not null ? $"{label} {range} (*MARK:{match.Mark})" : $"{label} {range}";
    }

    private static void AppendEncoded(StringBuilder sb, ReadOnlySpan<char> text)
    {
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '"':
                    sb.Append("&quot;");
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }
    }

    private static IGrammarSource Grammar(PlaygroundGrammar grammar) => grammar switch
    {
        PlaygroundGrammar.JavaScriptRegexp => TintGrammars.JavaScriptRegexp,
        PlaygroundGrammar.PythonRegexp => TintGrammars.PythonRegexp,
        _ => throw new ArgumentOutOfRangeException(nameof(grammar)),
    };
}
