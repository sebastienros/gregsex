using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace GregsEx.Playground;

/// <summary>Executes regular expressions across every GregsEx profile and .NET's BCL Regex.</summary>
public static class PlaygroundEngine
{
    private const int DefaultTimeoutMs = 500;
    private const int MaxReplacementOutputChars = 1 << 20;

    /// <summary>Compiles and executes <paramref name="pattern"/> against <paramref name="input"/> under <paramref name="profile"/>.</summary>
    public static PlaygroundResult Run(
        PlaygroundProfile profile,
        string pattern,
        string input,
        string replacement,
        PlaygroundOptions options,
        PlaygroundView view)
    {
        pattern ??= "";
        input ??= "";
        replacement ??= "";
        options ??= new PlaygroundOptions();

        var maxMatches = Math.Clamp(options.MaxMatches, 1, 5_000);
        var maxWork = Math.Clamp(options.MaxWork, 1_000, 50_000_000);
        var timeout = TimeSpan.FromMilliseconds(DefaultTimeoutMs);

        return profile switch
        {
            PlaygroundProfile.EcmaScript => RunEcmaScript(pattern, input, replacement, options, view, maxMatches, maxWork, timeout),
            PlaygroundProfile.Pcre2 => RunPcre2(pattern, input, replacement, options, view, maxMatches, maxWork, timeout),
            PlaygroundProfile.Oniguruma => RunOniguruma(pattern, input, options, maxMatches, maxWork, timeout),
            PlaygroundProfile.Xsd => RunXsd(pattern, input, options, maxWork, timeout),
            PlaygroundProfile.XPath => RunXPath(pattern, input, replacement, options, view, maxMatches, maxWork, timeout),
            PlaygroundProfile.PosixExtended => RunPosix(pattern, input, options, PosixDialect.Extended, maxMatches, maxWork, timeout),
            PlaygroundProfile.PosixBasic => RunPosix(pattern, input, options, PosixDialect.Basic, maxMatches, maxWork, timeout),
            PlaygroundProfile.RegularCore => RunRegularCore(pattern, input, options, maxMatches, maxWork, timeout),
            PlaygroundProfile.DotNet => RunDotNet(pattern, input, replacement, options, view, maxMatches, timeout),
            _ => throw new ArgumentOutOfRangeException(nameof(profile)),
        };
    }

    private static PlaygroundResult RunEcmaScript(
        string pattern,
        string input,
        string replacement,
        PlaygroundOptions options,
        PlaygroundView view,
        int maxMatches,
        long maxWork,
        TimeSpan timeout)
    {
        var flags = EcmaScriptFlags.None;
        if (options.EcmaHasIndices)
        { flags |= EcmaScriptFlags.HasIndices; }
        if (options.EcmaGlobal)
        { flags |= EcmaScriptFlags.Global; }
        if (options.EcmaIgnoreCase)
        { flags |= EcmaScriptFlags.IgnoreCase; }
        if (options.EcmaMultiline)
        { flags |= EcmaScriptFlags.Multiline; }
        if (options.EcmaDotAll)
        { flags |= EcmaScriptFlags.DotAll; }
        if (options.EcmaUnicodeSets)
        { flags |= EcmaScriptFlags.UnicodeSets; }
        else if (options.EcmaUnicode)
        { flags |= EcmaScriptFlags.Unicode; }
        if (options.EcmaSticky)
        { flags |= EcmaScriptFlags.Sticky; }

        var profile = new EcmaScriptProfile(flags, options.UnicodeVersion);
        var compileOptions = new RegexCompileOptions(
            inputKind: RegexInputKind.Utf16,
            executionMode: options.ExecutionMode,
            defaultMatchLimits: new RegexMatchLimits(maxWork: maxWork));

        var sw = Stopwatch.StartNew();
        if (!RegexPattern.TryParse(pattern.AsSpan(), profile, out var compiled, out var diagnostic, compileOptions))
        {
            return ErrorResult(PlaygroundProfile.EcmaScript, profile.Id, profile.DataId, "UTF-16 code units", sw.Elapsed,
                FromDiagnostic("Syntax error", diagnostic));
        }

        var compileTime = sw.Elapsed;
        var matchOptions = new RegexMatchOptions
        {
            Timeout = timeout,
            Limits = new RegexMatchLimits(maxWork: maxWork),
        };

        var matches = new List<PlaygroundMatch>();
        var namedSet = new List<string>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var truncated = false;
        string? replaceOutput = null;
        string? replaceNote = null;
        IReadOnlyList<string>? splitItems = null;
        string? splitNote = null;
        var notes = new List<string>
        {
            profile.UsesAnnexB
                ? "Legacy mode (Annex B web compatibility grammar active; enable u or v for strict Unicode mode)."
                : options.EcmaUnicodeSets
                    ? "Unicode sets mode (v): supports set subtraction (--), intersection (&&), and properties of strings."
                    : "Unicode mode (u): code-point matching and strict syntax."
        };

        sw.Restart();
        try
        {
            using var matcher = EcmaScriptMatcher.Bind(compiled!);

            if ((flags & EcmaScriptFlags.Global) != 0)
            {
                var all = matcher.MatchAll(input, matchOptions);
                var index = 0;
                foreach (var exec in all)
                {
                    if (index >= maxMatches)
                    {
                        truncated = true;
                        break;
                    }

                    index++;
                    matches.Add(BuildEcmaMatch(index, input, exec, seenNames, namedSet));
                }
            }
            else if ((flags & EcmaScriptFlags.Sticky) != 0)
            {
                // Sticky without global matches only at LastIndex (0).
                var single = matcher.Match(input, matchOptions)?.Single;
                if (single is not null)
                {
                    matches.Add(BuildEcmaMatch(1, input, single, seenNames, namedSet));
                }
            }
            else
            {
                var single = matcher.Match(input, matchOptions)?.Single;
                if (single is not null)
                {
                    matches.Add(BuildEcmaMatch(1, input, single, seenNames, namedSet));
                }
            }

            if (view == PlaygroundView.Replace || replacement.Length > 0)
            {
                matcher.LastIndex = 0;
                replaceOutput = (flags & EcmaScriptFlags.Global) != 0
                    ? matcher.ReplaceAll(input, replacement, matchOptions)
                    : matcher.Replace(input, replacement, matchOptions);
                replaceNote = (flags & EcmaScriptFlags.Global) != 0
                    ? "Replaced all matches using ECMAScript replacement syntax ($$, $&, $`, $', $1, $<name>)."
                    : "Replaced first match (enable the g flag to replace all matches).";
            }

            if (view == PlaygroundView.Split)
            {
                matcher.LastIndex = 0;
                var parts = matcher.Split(input, limit: maxMatches, options: matchOptions);
                splitItems = parts.Select(p => p ?? "<undefined>").ToArray();
            }
        }
        catch (RegexExecutionException ex)
        {
            return ErrorResult(PlaygroundProfile.EcmaScript, profile.Id, profile.DataId, "UTF-16 code units", compileTime,
                FromExecutionFailure(ex.Failure), sw.Elapsed);
        }

        var matchTime = sw.Elapsed;
        return new PlaygroundResult
        {
            Profile = PlaygroundProfile.EcmaScript,
            ProfileId = profile.Id,
            DataId = profile.DataId,
            InputUnits = "UTF-16 code units",
            ExecutionBackend = FormatBackend(compiled!.ExecutionBackend, options.ExecutionMode),
            GroupCount = compiled.GroupCount,
            NamedGroups = namedSet,
            Matches = matches,
            Truncated = truncated,
            ReplacementOutput = replaceOutput,
            ReplacementNote = replaceNote,
            SplitItems = splitItems,
            SplitNote = splitNote,
            Notes = notes,
            CompileTime = compileTime,
            MatchTime = matchTime,
        };
    }

    private static PlaygroundMatch BuildEcmaMatch(
        int index,
        string input,
        EcmaScriptExecResult exec,
        HashSet<string> seenNames,
        List<string> namedSet)
    {
        var captures = exec.Captures;
        var names = exec.Names;
        var nameByIndex = new Dictionary<int, string>();

        // EcmaScriptExecResult exposes named captures with their resolved final capture.
        // Map participating named captures back to their group slots for display.
        var usedSlots = new HashSet<int>();
        for (var i = 0; i < names.Length; i++)
        {
            var named = names[i];
            if (seenNames.Add(named.Name))
            {
                namedSet.Add(named.Name);
            }

            for (var g = 1; g < captures.Length; g++)
            {
                if (!usedSlots.Contains(g) && captures[g] == named.Capture)
                {
                    nameByIndex[g] = named.Name;
                    usedSlots.Add(g);
                    break;
                }
            }
        }

        var groups = new List<PlaygroundGroup>(captures.Length);
        for (var g = 0; g < captures.Length; g++)
        {
            var c = captures[g];
            nameByIndex.TryGetValue(g, out var groupName);
            var text = c.Participated ? input.Substring(c.Index, c.Length) : "";
            groups.Add(new PlaygroundGroup(g, groupName, c.Participated, c.Index, c.Index + c.Length, c.Length, text));
        }

        // Include any unmatched named group aliases that did not match a slot uniquely.
        var range = exec.Range;
        return new PlaygroundMatch(
            index,
            range.Index,
            range.Index + range.Length,
            range.Length,
            range.Index,
            range.Index + range.Length,
            input.Substring(range.Index, range.Length),
            groups);
    }

    private static PlaygroundResult RunPcre2(
        string pattern,
        string input,
        string replacement,
        PlaygroundOptions options,
        PlaygroundView view,
        int maxMatches,
        long maxWork,
        TimeSpan timeout)
    {
        var flags = Pcre2CompileFlags.None;
        if (options.Pcre2Utf)
        { flags |= Pcre2CompileFlags.Utf; }
        if (options.Pcre2Ucp)
        { flags |= Pcre2CompileFlags.Ucp; }
        if (options.Pcre2Caseless)
        { flags |= Pcre2CompileFlags.Caseless; }
        if (options.Pcre2Multiline)
        { flags |= Pcre2CompileFlags.Multiline; }
        if (options.Pcre2DotAll)
        { flags |= Pcre2CompileFlags.Dotall; }
        if (options.Pcre2ExtendedMore)
        { flags |= Pcre2CompileFlags.ExtendedMore; }
        else if (options.Pcre2Extended)
        { flags |= Pcre2CompileFlags.Extended; }
        if (options.Pcre2Ungreedy)
        { flags |= Pcre2CompileFlags.Ungreedy; }
        if (options.Pcre2DupNames)
        { flags |= Pcre2CompileFlags.Dupnames; }
        if (options.Pcre2Anchored)
        { flags |= Pcre2CompileFlags.Anchored; }
        if (options.Pcre2EndAnchored)
        { flags |= Pcre2CompileFlags.Endanchored; }
        if (options.Pcre2NoAutoCapture)
        { flags |= Pcre2CompileFlags.NoAutoCapture; }

        var width = options.Pcre2Utf8 ? Pcre2CodeUnitWidth.Eight : Pcre2CodeUnitWidth.Sixteen;
        var units = options.Pcre2Utf8 ? (options.Pcre2Utf ? "UTF-8 bytes" : "8-bit bytes") : "UTF-16 code units";
        var profile = new Pcre2Profile(width: width, flags: flags);
        var compileOptions = new Pcre2CompileOptions(
            defaultMatchLimits: new Pcre2MatchLimits(maxWork: maxWork),
            executionMode: options.ExecutionMode);

        var sw = Stopwatch.StartNew();
        Pcre2Pattern? compiled;
        Pcre2Diagnostic pcreDiagnostic;
        var parsed = options.Pcre2Utf8
            ? Pcre2Functions.TryParse(Encoding.UTF8.GetBytes(pattern), profile, out compiled, out pcreDiagnostic, compileOptions)
            : Pcre2Functions.TryParse(pattern.AsSpan(), profile, out compiled, out pcreDiagnostic, compileOptions);

        if (!parsed)
        {
            var code = pcreDiagnostic.SourceError != Pcre2ErrorCode.None
                ? $"{pcreDiagnostic.Diagnostic.Code} (PCRE2: {pcreDiagnostic.SourceError})"
                : pcreDiagnostic.Diagnostic.Code.ToString();
            var message = pcreDiagnostic.Diagnostic.Message ?? pcreDiagnostic.Kind.ToString();
            var offset = pcreDiagnostic.NativeOffset >= 0 ? pcreDiagnostic.NativeOffset : pcreDiagnostic.Diagnostic.Offset;
            return ErrorResult(PlaygroundProfile.Pcre2, profile.Id, profile.DataId, units, sw.Elapsed,
                new PlaygroundDiagnostic($"PCRE2 {pcreDiagnostic.Kind}", code, message, offset, pcreDiagnostic.Diagnostic.Length,
                    pcreDiagnostic.Diagnostic.LocationUnit.ToString()));
        }

        var compileTime = sw.Elapsed;
        var matchFlags = Pcre2MatchFlags.None;
        if (options.Pcre2PartialHard)
        { matchFlags |= Pcre2MatchFlags.PartialHard; }
        else if (options.Pcre2PartialSoft)
        { matchFlags |= Pcre2MatchFlags.PartialSoft; }

        var matchOptions = new Pcre2MatchOptions
        {
            Flags = matchFlags,
            Timeout = timeout,
            Limits = new Pcre2MatchLimits(maxWork: maxWork),
        };

        var namedEntries = compiled!.GetNamedGroups().ToArray();
        var nameByNumber = new Dictionary<int, string>();
        var namedList = new List<string>();
        foreach (var entry in namedEntries)
        {
            nameByNumber.TryAdd(entry.Number, entry.Name);
            namedList.Add($"{entry.Name} (#{entry.Number})");
        }

        var matches = new List<PlaygroundMatch>();
        var truncated = false;
        string? replaceOutput = null;
        string? replaceNote = null;
        long workConsumed = 0;
        var notes = new List<string>();

        if (compiled.ProjectionRestrictions != Pcre2ProjectionRestrictions.None)
        {
            notes.Add($"Native PCRE2 constructs active ({compiled.ProjectionRestrictions}): uses typed Pcre2Workspace.");
        }

        sw.Restart();
        using var workspace = compiled.CreateWorkspace(new Pcre2WorkspaceOptions(allowGrowth: true));
        var pairs = new Pcre2OffsetPair[Math.Max(1, compiled.GroupCount)];

        if (options.Pcre2Utf8)
        {
            var inputBytes = Encoding.UTF8.GetBytes(input);
            var byteToChar = BuildUtf8ByteToCharMap(input, inputBytes.Length);
            var useIteration = options.FindAll && matchFlags == Pcre2MatchFlags.None;

            if (useIteration)
            {
                using var iteration = workspace.CreateIteration(0, matchOptions);
                var count = 0;
                while (true)
                {
                    var res = iteration.Next(inputBytes, pairs);
                    if (res.Status == Pcre2MatchStatus.NoMatch)
                    {
                        break;
                    }

                    if (res.Status is Pcre2MatchStatus.Match or Pcre2MatchStatus.Partial)
                    {
                        if (count >= maxMatches)
                        {
                            truncated = true;
                            break;
                        }

                        count++;
                        matches.Add(BuildPcre2ByteMatch(count, compiled, inputBytes, byteToChar, pairs, res, nameByNumber));
                        if (res.Status == Pcre2MatchStatus.Partial)
                        {
                            break;
                        }
                    }
                    else
                    {
                        return ErrorResult(PlaygroundProfile.Pcre2, profile.Id, profile.DataId, units, compileTime,
                            FromPcre2Failure(res), sw.Elapsed);
                    }
                }
            }
            else
            {
                var res = workspace.Match(inputBytes, 0, pairs, matchOptions);
                if (res.Status is Pcre2MatchStatus.Match or Pcre2MatchStatus.Partial)
                {
                    matches.Add(BuildPcre2ByteMatch(1, compiled, inputBytes, byteToChar, pairs, res, nameByNumber));
                }
                else if (res.Status != Pcre2MatchStatus.NoMatch)
                {
                    return ErrorResult(PlaygroundProfile.Pcre2, profile.Id, profile.DataId, units, compileTime,
                        FromPcre2Failure(res), sw.Elapsed);
                }
            }

            workConsumed = workspace.LastWork;

            if (view == PlaygroundView.Replace || replacement.Length > 0)
            {
                var repBytes = Encoding.UTF8.GetBytes(replacement);
                var subFlags = (options.FindAll ? Pcre2SubstituteFlags.Global : Pcre2SubstituteFlags.None) | Pcre2SubstituteFlags.OverflowLength;
                var buffer = new byte[Math.Min(Math.Max(inputBytes.Length * 2 + 256, 512), MaxReplacementOutputChars)];
                var sub = workspace.Substitute(inputBytes, 0, repBytes, buffer, subFlags, matchOptions);
                if (sub.NativeReturnCode == (int)Pcre2ErrorCode.Nomemory && sub.RequiredCapacity > 0 && sub.RequiredCapacity <= MaxReplacementOutputChars)
                {
                    buffer = new byte[(int)sub.RequiredCapacity];
                    sub = workspace.Substitute(inputBytes, 0, repBytes, buffer, subFlags, matchOptions);
                }

                if (sub.NativeReturnCode >= 0)
                {
                    replaceOutput = Encoding.UTF8.GetString(buffer, 0, sub.OutputUnits);
                    replaceNote = $"PCRE2 substitution completed ({sub.NativeReturnCode} replacement{(sub.NativeReturnCode == 1 ? "" : "s")}).";
                }
                else
                {
                    replaceNote = $"PCRE2 substitution failed: {(Pcre2ErrorCode)sub.NativeReturnCode} ({sub.NativeReturnCode}).";
                }
            }
        }
        else
        {
            var useIteration = options.FindAll && matchFlags == Pcre2MatchFlags.None;

            if (useIteration)
            {
                using var iteration = workspace.CreateIteration(0, matchOptions);
                var count = 0;
                while (true)
                {
                    var res = iteration.Next(input.AsSpan(), pairs);
                    if (res.Status == Pcre2MatchStatus.NoMatch)
                    {
                        break;
                    }

                    if (res.Status is Pcre2MatchStatus.Match or Pcre2MatchStatus.Partial)
                    {
                        if (count >= maxMatches)
                        {
                            truncated = true;
                            break;
                        }

                        count++;
                        matches.Add(BuildPcre2CharMatch(count, compiled, input, pairs, res, nameByNumber));
                        if (res.Status == Pcre2MatchStatus.Partial)
                        {
                            break;
                        }
                    }
                    else
                    {
                        return ErrorResult(PlaygroundProfile.Pcre2, profile.Id, profile.DataId, units, compileTime,
                            FromPcre2Failure(res), sw.Elapsed);
                    }
                }
            }
            else
            {
                var res = workspace.Match(input.AsSpan(), 0, pairs, matchOptions);
                if (res.Status is Pcre2MatchStatus.Match or Pcre2MatchStatus.Partial)
                {
                    matches.Add(BuildPcre2CharMatch(1, compiled, input, pairs, res, nameByNumber));
                }
                else if (res.Status != Pcre2MatchStatus.NoMatch)
                {
                    return ErrorResult(PlaygroundProfile.Pcre2, profile.Id, profile.DataId, units, compileTime,
                        FromPcre2Failure(res), sw.Elapsed);
                }
            }

            workConsumed = workspace.LastWork;

            if (view == PlaygroundView.Replace || replacement.Length > 0)
            {
                var subFlags = (options.FindAll ? Pcre2SubstituteFlags.Global : Pcre2SubstituteFlags.None) | Pcre2SubstituteFlags.OverflowLength;
                var buffer = new char[Math.Min(Math.Max(input.Length * 2 + 256, 512), MaxReplacementOutputChars)];
                var sub = workspace.Substitute(input.AsSpan(), 0, replacement.AsSpan(), buffer, subFlags, matchOptions);
                if (sub.NativeReturnCode == (int)Pcre2ErrorCode.Nomemory && sub.RequiredCapacity > 0 && sub.RequiredCapacity <= MaxReplacementOutputChars)
                {
                    buffer = new char[(int)sub.RequiredCapacity];
                    sub = workspace.Substitute(input.AsSpan(), 0, replacement.AsSpan(), buffer, subFlags, matchOptions);
                }

                if (sub.NativeReturnCode >= 0)
                {
                    replaceOutput = new string(buffer, 0, sub.OutputUnits);
                    replaceNote = $"PCRE2 substitution completed ({sub.NativeReturnCode} replacement{(sub.NativeReturnCode == 1 ? "" : "s")}).";
                }
                else
                {
                    replaceNote = $"PCRE2 substitution failed: {(Pcre2ErrorCode)sub.NativeReturnCode} ({sub.NativeReturnCode}).";
                }
            }
        }

        var matchTime = sw.Elapsed;
        return new PlaygroundResult
        {
            Profile = PlaygroundProfile.Pcre2,
            ProfileId = compiled.Profile.Id,
            DataId = compiled.Profile.DataId,
            InputUnits = units,
            ExecutionBackend = FormatBackend(compiled.ExecutionBackend, options.ExecutionMode),
            GroupCount = compiled.GroupCount,
            NamedGroups = namedList,
            Matches = matches,
            Truncated = truncated,
            ReplacementOutput = replaceOutput,
            ReplacementNote = replaceNote,
            SplitNote = "PCRE2 does not define a host split function; use Matches or Replace.",
            Notes = notes,
            CompileTime = compileTime,
            MatchTime = matchTime,
            WorkConsumed = workConsumed,
        };
    }

    private static PlaygroundMatch BuildPcre2CharMatch(
        int index,
        Pcre2Pattern compiled,
        string input,
        Pcre2OffsetPair[] pairs,
        Pcre2MatchResult result,
        Dictionary<int, string> nameByNumber)
    {
        var isPartial = result.Status == Pcre2MatchStatus.Partial;
        var mark = result.MarkIndex >= 0 ? compiled.GetMarkChars(result.MarkIndex).ToString() : null;
        var p0 = pairs[0];
        var reversed = p0.Participated && p0.End < p0.Start;
        var lo = Math.Clamp(Math.Min(p0.Start, p0.End), 0, input.Length);
        var hi = Math.Clamp(Math.Max(p0.Start, p0.End), lo, input.Length);

        var groups = new List<PlaygroundGroup>(isPartial ? 1 : pairs.Length);
        var limit = isPartial ? 1 : pairs.Length;
        for (var g = 0; g < limit; g++)
        {
            var pair = pairs[g];
            nameByNumber.TryGetValue(g, out var groupName);
            if (!pair.Participated)
            {
                groups.Add(new PlaygroundGroup(g, groupName, false, 0, 0, 0, ""));
            }
            else
            {
                var gLo = Math.Clamp(Math.Min(pair.Start, pair.End), 0, input.Length);
                var gHi = Math.Clamp(Math.Max(pair.Start, pair.End), gLo, input.Length);
                var text = input.Substring(gLo, gHi - gLo);
                groups.Add(new PlaygroundGroup(g, groupName, true, pair.Start, pair.End, Math.Max(0, pair.End - pair.Start), text));
            }
        }

        return new PlaygroundMatch(
            index,
            p0.Start,
            p0.End,
            Math.Max(0, p0.End - p0.Start),
            lo,
            hi,
            p0.Participated ? input.Substring(lo, hi - lo) : "",
            groups,
            IsPartial: isPartial,
            Mark: mark,
            IsReversed: reversed);
    }

    private static PlaygroundMatch BuildPcre2ByteMatch(
        int index,
        Pcre2Pattern compiled,
        byte[] inputBytes,
        int[] byteToChar,
        Pcre2OffsetPair[] pairs,
        Pcre2MatchResult result,
        Dictionary<int, string> nameByNumber)
    {
        var isPartial = result.Status == Pcre2MatchStatus.Partial;
        var mark = result.MarkIndex >= 0 ? Encoding.UTF8.GetString(compiled.GetMarkBytes(result.MarkIndex)) : null;
        var p0 = pairs[0];
        var reversed = p0.Participated && p0.End < p0.Start;
        var lo = Math.Clamp(Math.Min(p0.Start, p0.End), 0, inputBytes.Length);
        var hi = Math.Clamp(Math.Max(p0.Start, p0.End), lo, inputBytes.Length);

        var groups = new List<PlaygroundGroup>(isPartial ? 1 : pairs.Length);
        var limit = isPartial ? 1 : pairs.Length;
        for (var g = 0; g < limit; g++)
        {
            var pair = pairs[g];
            nameByNumber.TryGetValue(g, out var groupName);
            if (!pair.Participated)
            {
                groups.Add(new PlaygroundGroup(g, groupName, false, 0, 0, 0, ""));
            }
            else
            {
                var gLo = Math.Clamp(Math.Min(pair.Start, pair.End), 0, inputBytes.Length);
                var gHi = Math.Clamp(Math.Max(pair.Start, pair.End), gLo, inputBytes.Length);
                var text = Encoding.UTF8.GetString(inputBytes, gLo, gHi - gLo);
                groups.Add(new PlaygroundGroup(g, groupName, true, pair.Start, pair.End, Math.Max(0, pair.End - pair.Start), text));
            }
        }

        return new PlaygroundMatch(
            index,
            p0.Start,
            p0.End,
            Math.Max(0, p0.End - p0.Start),
            byteToChar[lo],
            byteToChar[hi],
            p0.Participated ? Encoding.UTF8.GetString(inputBytes, lo, hi - lo) : "",
            groups,
            IsPartial: isPartial,
            Mark: mark,
            IsReversed: reversed);
    }

    private static PlaygroundResult RunOniguruma(
        string pattern,
        string input,
        PlaygroundOptions options,
        int maxMatches,
        long maxWork,
        TimeSpan timeout)
    {
        var flags = OnigurumaOptions.None;
        if (options.OnigIgnoreCase)
        { flags |= OnigurumaOptions.IgnoreCase; }
        if (options.OnigMultiline)
        { flags |= OnigurumaOptions.Multiline; }
        if (options.OnigExtended)
        { flags |= OnigurumaOptions.Extended; }
        if (options.OnigDontCaptureGroup)
        { flags |= OnigurumaOptions.DontCaptureGroup; }
        else if (options.OnigCaptureGroup)
        { flags |= OnigurumaOptions.CaptureGroup; }

        var profile = new OnigurumaProfile(flags);
        var compileOptions = new OnigurumaCompileOptions(
            defaultMatchLimits: new RegexMatchLimits(maxWork: maxWork),
            executionMode: options.ExecutionMode);

        var sw = Stopwatch.StartNew();
        if (!OnigurumaPattern.TryParse(pattern.AsSpan(), profile, out var compiled, out var diagnostic, compileOptions))
        {
            return ErrorResult(PlaygroundProfile.Oniguruma, profile.Id, profile.DataId, "UTF-16 code units", sw.Elapsed,
                FromDiagnostic("Syntax error", diagnostic));
        }

        var compileTime = sw.Elapsed;
        var namedList = new List<string>();
        for (var g = 1; g < compiled!.GroupCount; g++)
        {
            if (compiled.GetGroupName(g) is { } name)
            {
                namedList.Add($"{name} (#{g})");
            }
        }

        var workspace = compiled.CreateWorkspace();
        var captures = new RegexCapture[compiled.GroupCount];
        var matchOptions = new RegexMatchOptions
        {
            Timeout = timeout,
            Limits = new RegexMatchLimits(maxWork: maxWork),
        };

        var matches = new List<PlaygroundMatch>();
        var truncated = false;
        long totalWork = 0;

        sw.Restart();
        var startAt = 0;
        var count = 0;
        while (startAt <= input.Length)
        {
            var status = workspace.FindCaptures(input.AsSpan(), startAt, captures, out var range, matchOptions);
            totalWork += workspace.LastWork;

            if (status == RegexSearchStatus.NoMatch)
            {
                break;
            }

            if (status != RegexSearchStatus.Match)
            {
                return ErrorResult(PlaygroundProfile.Oniguruma, profile.Id, profile.DataId, "UTF-16 code units", compileTime,
                    new PlaygroundDiagnostic("Execution error", status.ToString(), $"Oniguruma search ended with status {status}."), sw.Elapsed);
            }

            if (count >= maxMatches)
            {
                truncated = true;
                break;
            }

            count++;
            var groups = new List<PlaygroundGroup>(captures.Length);
            for (var g = 0; g < captures.Length; g++)
            {
                var c = captures[g];
                var name = g == 0 ? null : compiled.GetGroupName(g);
                var text = c.Participated ? input.Substring(c.Index, c.Length) : "";
                groups.Add(new PlaygroundGroup(g, name, c.Participated, c.Index, c.Index + c.Length, c.Length, text));
            }

            matches.Add(new PlaygroundMatch(
                count,
                range.Index,
                range.Index + range.Length,
                range.Length,
                range.Index,
                range.Index + range.Length,
                input.Substring(range.Index, range.Length),
                groups));

            if (!options.FindAll)
            {
                break;
            }

            var next = range.Index + range.Length;
            if (next <= startAt)
            {
                startAt = AdvanceUtf16Scalar(input, next);
            }
            else
            {
                startAt = next;
            }
        }

        var matchTime = sw.Elapsed;
        return new PlaygroundResult
        {
            Profile = PlaygroundProfile.Oniguruma,
            ProfileId = profile.Id,
            DataId = profile.DataId,
            InputUnits = "UTF-16 code units",
            ExecutionBackend = FormatBackend(compiled.ExecutionBackend, options.ExecutionMode),
            GroupCount = compiled.GroupCount,
            NamedGroups = namedList,
            Matches = matches,
            Truncated = truncated,
            ReplacementNote = "Oniguruma focuses on matching and TextMate multi-pattern scanning; replacement is not part of the Oniguruma profile.",
            SplitNote = "Oniguruma does not define a host split operation.",
            Notes = ["In Oniguruma Ruby syntax, Multiline (m) makes '.' match newlines (like DotAll in ECMAScript/PCRE2)."],
            CompileTime = compileTime,
            MatchTime = matchTime,
            WorkConsumed = totalWork,
        };
    }

    private static PlaygroundResult RunXsd(
        string pattern,
        string input,
        PlaygroundOptions options,
        long maxWork,
        TimeSpan timeout)
    {
        var profile = new XsdProfile(options.UnicodeVersion);
        var inputKind = options.XsdUtf8 ? RegexInputKind.Utf8 : RegexInputKind.Utf16;
        var units = options.XsdUtf8 ? "UTF-8 bytes" : "UTF-16 code units";
        var compileOptions = new RegexCompileOptions(
            inputKind: inputKind,
            executionMode: options.ExecutionMode,
            defaultMatchLimits: new RegexMatchLimits(maxWork: maxWork));

        var sw = Stopwatch.StartNew();
        if (!RegexPattern.TryParse(pattern.AsSpan(), profile, out var compiled, out var diagnostic, compileOptions))
        {
            return ErrorResult(PlaygroundProfile.Xsd, profile.Id, profile.DataId, units, sw.Elapsed,
                FromDiagnostic("Syntax error", diagnostic));
        }

        var compileTime = sw.Elapsed;
        var matchOptions = new RegexMatchOptions
        {
            Timeout = timeout,
            Limits = new RegexMatchLimits(maxWork: maxWork),
        };

        var matches = new List<PlaygroundMatch>();
        sw.Restart();
        using var workspace = compiled!.CreateWorkspace();

        if (options.XsdUtf8)
        {
            var inputBytes = Encoding.UTF8.GetBytes(input);
            var status = workspace.Find(inputBytes, 0, out var range, matchOptions);
            if (status == RegexSearchStatus.Match)
            {
                var groups = new List<PlaygroundGroup>
                {
                    new(0, null, true, range.Index, range.Index + range.Length, range.Length, input),
                };
                matches.Add(new PlaygroundMatch(1, range.Index, range.Index + range.Length, range.Length, 0, input.Length, input, groups));
            }
            else if (status != RegexSearchStatus.NoMatch)
            {
                return ErrorResult(PlaygroundProfile.Xsd, profile.Id, profile.DataId, units, compileTime,
                    FromExecutionFailure(workspace.LastFailure), sw.Elapsed);
            }
        }
        else
        {
            var status = workspace.Find(input.AsSpan(), 0, out var range, matchOptions);
            if (status == RegexSearchStatus.Match)
            {
                var groups = new List<PlaygroundGroup>
                {
                    new(0, null, true, range.Index, range.Index + range.Length, range.Length, input),
                };
                matches.Add(new PlaygroundMatch(1, range.Index, range.Index + range.Length, range.Length, range.Index, range.Index + range.Length, input, groups));
            }
            else if (status != RegexSearchStatus.NoMatch)
            {
                return ErrorResult(PlaygroundProfile.Xsd, profile.Id, profile.DataId, units, compileTime,
                    FromExecutionFailure(workspace.LastFailure), sw.Elapsed);
            }
        }

        var matchTime = sw.Elapsed;
        return new PlaygroundResult
        {
            Profile = PlaygroundProfile.Xsd,
            ProfileId = profile.Id,
            DataId = profile.DataId,
            InputUnits = units,
            ExecutionBackend = FormatBackend(compiled.ExecutionBackend, options.ExecutionMode),
            GroupCount = compiled.GroupCount,
            Matches = matches,
            ReplacementNote = "XSD 1.1 defines whole-value membership only (no replacement or capturing groups).",
            SplitNote = "XSD 1.1 defines whole-value membership only.",
            Notes =
            [
                "XSD 1.1 Appendix G matches the entire input value (implicit anchors). ^ and $ are literal characters, and parentheses do not capture.",
                "Subject characters are validated against XML 1.0 Fifth Edition rules."
            ],
            CompileTime = compileTime,
            MatchTime = matchTime,
        };
    }

    private static PlaygroundResult RunXPath(
        string pattern,
        string input,
        string replacement,
        PlaygroundOptions options,
        PlaygroundView view,
        int maxMatches,
        long maxWork,
        TimeSpan timeout)
    {
        var flagsString = options.FormatXPathFlags();
        var flags = XPathFlags.None;
        if (options.XPathDotAll)
        { flags |= XPathFlags.DotAll; }
        if (options.XPathMultiline)
        { flags |= XPathFlags.Multiline; }
        if (options.XPathIgnoreCase)
        { flags |= XPathFlags.IgnoreCase; }
        if (options.XPathIgnoreWhitespace)
        { flags |= XPathFlags.IgnoreWhitespace; }
        if (options.XPathQuote)
        { flags |= XPathFlags.Quote; }

        var profile = new XPathProfile(flags, options.UnicodeVersion);
        var compileOptions = new RegexCompileOptions(
            inputKind: RegexInputKind.Utf16,
            executionMode: options.ExecutionMode,
            defaultMatchLimits: new RegexMatchLimits(maxWork: maxWork));

        var sw = Stopwatch.StartNew();
        if (!RegexPattern.TryParse(pattern.AsSpan(), profile, out var compiled, out var diagnostic, compileOptions))
        {
            return ErrorResult(PlaygroundProfile.XPath, profile.Id, profile.DataId, "UTF-16 code units", sw.Elapsed,
                FromDiagnostic("XPath syntax error", diagnostic));
        }

        var compileTime = sw.Elapsed;
        var matchOptions = new RegexMatchOptions
        {
            Timeout = timeout,
            Limits = new RegexMatchLimits(maxWork: maxWork),
        };

        var matches = new List<PlaygroundMatch>();
        var truncated = false;
        string? replaceOutput = null;
        string? replaceNote = null;
        IReadOnlyList<string>? splitItems = null;
        string? splitNote = null;
        List<PlaygroundAnalyzeItem>? analyzeItems = null;
        var notes = new List<string>();

        sw.Restart();
        try
        {
            // First try AnalyzeString, which yields non-overlapping matches & nested participating groups.
            // If the pattern matches the empty string (FORX0003), fall back to workspace FindCaptures so Matches still works.
            try
            {
                var analysis = XPathFunctions.AnalyzeString(input, pattern, flagsString, compileOptions, matchOptions, unicodeVersion: options.UnicodeVersion);
                analyzeItems = BuildAnalyzeItems(analysis);

                var matchIndex = 0;
                var nodes = analysis.Nodes;
                var i = 0;
                while (i < nodes.Count)
                {
                    if (nodes[i].Kind == XPathAnalyzeNodeKind.Match)
                    {
                        var matchNode = nodes[i];
                        var matchNodeIndex = i;
                        var groupSlots = new PlaygroundGroup?[compiled!.GroupCount];
                        groupSlots[0] = new PlaygroundGroup(0, null, true, matchNode.Range.Index, matchNode.Range.Index + matchNode.Range.Length,
                            matchNode.Range.Length, input.Substring(matchNode.Range.Index, matchNode.Range.Length));

                        i++;
                        while (i < nodes.Count && nodes[i].ParentIndex != -1)
                        {
                            if (nodes[i].Kind == XPathAnalyzeNodeKind.Group && nodes[i].GroupNumber < groupSlots.Length)
                            {
                                var g = nodes[i];
                                groupSlots[g.GroupNumber] = new PlaygroundGroup(g.GroupNumber, null, true,
                                    g.Range.Index, g.Range.Index + g.Range.Length, g.Range.Length,
                                    input.Substring(g.Range.Index, g.Range.Length));
                            }
                            i++;
                        }

                        if (matchIndex < maxMatches && (options.FindAll || matchIndex == 0))
                        {
                            matchIndex++;
                            var groups = new List<PlaygroundGroup>(groupSlots.Length);
                            for (var g = 0; g < groupSlots.Length; g++)
                            {
                                groups.Add(groupSlots[g] ?? new PlaygroundGroup(g, null, false, 0, 0, 0, ""));
                            }

                            matches.Add(new PlaygroundMatch(
                                matchIndex,
                                matchNode.Range.Index,
                                matchNode.Range.Index + matchNode.Range.Length,
                                matchNode.Range.Length,
                                matchNode.Range.Index,
                                matchNode.Range.Index + matchNode.Range.Length,
                                input.Substring(matchNode.Range.Index, matchNode.Range.Length),
                                groups));
                        }
                        else if (options.FindAll)
                        {
                            truncated = true;
                        }
                    }
                    else
                    {
                        i++;
                    }
                }
            }
            catch (XPathRegexException ex) when (ex.Diagnostic.ErrorCode == XPathErrorCode.FORX0003)
            {
                notes.Add("FORX0003: pattern matches the zero-length string, so fn:analyze-string / fn:replace / fn:tokenize reject it; showing workspace matches instead.");
                using var workspace = compiled!.CreateWorkspace();
                var captures = new RegexCapture[compiled.GroupCount];
                var startAt = 0;
                var count = 0;
                while (startAt <= input.Length)
                {
                    var status = workspace.FindCaptures(input.AsSpan(), startAt, captures, out var range, matchOptions);
                    if (status == RegexSearchStatus.NoMatch)
                    {
                        break;
                    }

                    if (status != RegexSearchStatus.Match)
                    {
                        return ErrorResult(PlaygroundProfile.XPath, profile.Id, profile.DataId, "UTF-16 code units", compileTime,
                            FromExecutionFailure(workspace.LastFailure), sw.Elapsed);
                    }

                    if (count >= maxMatches)
                    {
                        truncated = true;
                        break;
                    }

                    count++;
                    matches.Add(BuildGenericCharMatch(count, input, range, captures));
                    if (!options.FindAll)
                    {
                        break;
                    }

                    var next = range.Index + range.Length;
                    startAt = next <= startAt ? AdvanceUtf16Scalar(input, next) : next;
                }
            }

            if (view == PlaygroundView.Replace || replacement.Length > 0)
            {
                try
                {
                    replaceOutput = XPathFunctions.Replace(input, pattern, replacement, flagsString, compileOptions, matchOptions, unicodeVersion: options.UnicodeVersion);
                    replaceNote = "Replaced all matches using W3C F&O 3.1 replacement syntax ($0, $1.., \\\\, \\$).";
                }
                catch (XPathRegexException ex)
                {
                    replaceNote = $"{ex.Diagnostic.ErrorCode}: {ex.Message}";
                }
            }

            if (view == PlaygroundView.Split)
            {
                try
                {
                    splitItems = XPathFunctions.Tokenize(input, pattern, flagsString, compileOptions, matchOptions, unicodeVersion: options.UnicodeVersion);
                    splitNote = "fn:tokenize(input, pattern, flags)";
                }
                catch (XPathRegexException ex)
                {
                    splitNote = $"{ex.Diagnostic.ErrorCode}: {ex.Message}";
                }
            }
        }
        catch (XPathRegexException ex)
        {
            return ErrorResult(PlaygroundProfile.XPath, profile.Id, profile.DataId, "UTF-16 code units", compileTime,
                new PlaygroundDiagnostic("XPath error", ex.Diagnostic.ErrorCode.ToString(), ex.Message), sw.Elapsed);
        }
        catch (RegexExecutionException ex)
        {
            return ErrorResult(PlaygroundProfile.XPath, profile.Id, profile.DataId, "UTF-16 code units", compileTime,
                FromExecutionFailure(ex.Failure), sw.Elapsed);
        }

        var matchTime = sw.Elapsed;
        return new PlaygroundResult
        {
            Profile = PlaygroundProfile.XPath,
            ProfileId = profile.Id,
            DataId = profile.DataId,
            InputUnits = "UTF-16 code units",
            ExecutionBackend = FormatBackend(compiled!.ExecutionBackend, options.ExecutionMode),
            GroupCount = compiled.GroupCount,
            Matches = matches,
            Truncated = truncated,
            ReplacementOutput = replaceOutput,
            ReplacementNote = replaceNote,
            SplitItems = splitItems,
            SplitNote = splitNote,
            AnalyzeItems = analyzeItems,
            Notes = notes,
            CompileTime = compileTime,
            MatchTime = matchTime,
        };
    }

    private static List<PlaygroundAnalyzeItem> BuildAnalyzeItems(XPathAnalyzeResult analysis)
    {
        var nodes = analysis.Nodes;
        var depths = new int[nodes.Count];
        var items = new List<PlaygroundAnalyzeItem>(nodes.Count);
        for (var i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            var depth = n.ParentIndex < 0 ? 0 : depths[n.ParentIndex] + 1;
            depths[i] = depth;
            var text = analysis.Input.Substring(n.Range.Index, n.Range.Length);
            items.Add(new PlaygroundAnalyzeItem(n.Kind.ToString(), depth, n.GroupNumber, n.Range.Index, n.Range.Length, text));
        }

        return items;
    }

    private static PlaygroundResult RunPosix(
        string pattern,
        string input,
        PlaygroundOptions options,
        PosixDialect dialect,
        int maxMatches,
        long maxWork,
        TimeSpan timeout)
    {
        var playgroundProfile = dialect == PosixDialect.Extended ? PlaygroundProfile.PosixExtended : PlaygroundProfile.PosixBasic;
        var flags = PosixCompileFlags.None;
        if (options.PosixIgnoreCase)
        { flags |= PosixCompileFlags.IgnoreCase; }
        if (options.PosixNewline)
        { flags |= PosixCompileFlags.Newline; }
        if (options.PosixNoSub)
        { flags |= PosixCompileFlags.NoSub; }

        var profile = new PosixProfile(dialect, flags);
        var compileOptions = new RegexCompileOptions(
            inputKind: RegexInputKind.Bytes,
            executionMode: options.ExecutionMode,
            defaultMatchLimits: new RegexMatchLimits(maxWork: maxWork));

        var sw = Stopwatch.StartNew();
        var patternBytes = Encoding.UTF8.GetBytes(pattern);
        if (!PosixFunctions.TryParse(patternBytes, profile, out var compiled, out var posixDiagnostic, compileOptions))
        {
            Span<byte> msgBuf = stackalloc byte[128];
            var msg = posixDiagnostic.Diagnostic.Message;
            if (string.IsNullOrEmpty(msg) && posixDiagnostic.ErrorCode != PosixErrorCode.None)
            {
                var written = PosixFunctions.RegError(posixDiagnostic.ErrorCode, msgBuf);
                msg = Encoding.ASCII.GetString(msgBuf[..Math.Max(0, Math.Min(written - 1, msgBuf.Length))]);
            }

            var code = posixDiagnostic.ErrorCode != PosixErrorCode.None
                ? $"{posixDiagnostic.Diagnostic.Code} ({posixDiagnostic.ErrorCode})"
                : posixDiagnostic.Diagnostic.Code.ToString();
            return ErrorResult(playgroundProfile, profile.Id, profile.DataId, "Bytes (C locale)", sw.Elapsed,
                new PlaygroundDiagnostic("POSIX syntax error", code, msg ?? code,
                    posixDiagnostic.Diagnostic.Offset, posixDiagnostic.Diagnostic.Length,
                    posixDiagnostic.Diagnostic.LocationUnit.ToString()));
        }

        var compileTime = sw.Elapsed;
        var inputBytes = Encoding.UTF8.GetBytes(input);
        var byteToChar = BuildUtf8ByteToCharMap(input, inputBytes.Length);

        var execFlags = PosixExecutionFlags.None;
        if (options.PosixNotBol)
        { execFlags |= PosixExecutionFlags.NotBol; }
        if (options.PosixNotEol)
        { execFlags |= PosixExecutionFlags.NotEol; }

        var matchOptions = new RegexMatchOptions
        {
            Timeout = timeout,
            Limits = new RegexMatchLimits(maxWork: maxWork),
        };

        var matches = new List<PlaygroundMatch>();
        var truncated = false;
        var notes = new List<string>
        {
            "POSIX Issue 7 C-byte profile selects the leftmost-longest match rather than ordered alternation. Operates on raw bytes (no NUL bytes)."
        };

        if (options.PosixNoSub)
        {
            notes.Add("REG_NOSUB is set: RegExec reports match presence only and leaves submatch offsets untouched.");
        }

        sw.Restart();
        using var workspace = compiled!.CreateWorkspace();
        var slotCount = options.PosixNoSub ? 0 : compiled.GroupCount;
        var slots = new PosixMatch[slotCount];

        if (options.PosixNoSub)
        {
            var status = PosixFunctions.RegExec(workspace, inputBytes, slots, execFlags, matchOptions);
            if (status == RegexSearchStatus.Match)
            {
                matches.Add(new PlaygroundMatch(1, 0, 0, 0, 0, 0, "(matched — REG_NOSUB omits offsets)", []));
            }
            else if (status != RegexSearchStatus.NoMatch)
            {
                return ErrorResult(playgroundProfile, profile.Id, profile.DataId, "Bytes (C locale)", compileTime,
                    FromExecutionFailure(workspace.LastFailure), sw.Elapsed);
            }
        }
        else
        {
            var offset = 0;
            var count = 0;
            while (offset <= inputBytes.Length)
            {
                var slice = inputBytes.AsSpan(offset);
                var iterFlags = execFlags;
                if (offset > 0 && !(options.PosixNewline && inputBytes[offset - 1] == (byte)'\n'))
                {
                    iterFlags |= PosixExecutionFlags.NotBol;
                }

                Array.Fill(slots, new PosixMatch(-1, -1));
                var status = PosixFunctions.RegExec(workspace, slice, slots, iterFlags, matchOptions);
                if (status == RegexSearchStatus.NoMatch)
                {
                    break;
                }

                if (status != RegexSearchStatus.Match)
                {
                    return ErrorResult(playgroundProfile, profile.Id, profile.DataId, "Bytes (C locale)", compileTime,
                        FromExecutionFailure(workspace.LastFailure), sw.Elapsed);
                }

                if (count >= maxMatches)
                {
                    truncated = true;
                    break;
                }

                count++;
                var m0 = slots[0];
                var absStart = offset + m0.Start;
                var absEnd = offset + m0.End;
                var groups = new List<PlaygroundGroup>(slots.Length);
                for (var g = 0; g < slots.Length; g++)
                {
                    var s = slots[g];
                    if (s.Start < 0 || s.End < s.Start)
                    {
                        groups.Add(new PlaygroundGroup(g, null, false, 0, 0, 0, ""));
                    }
                    else
                    {
                        var gs = offset + s.Start;
                        var ge = offset + s.End;
                        groups.Add(new PlaygroundGroup(g, null, true, gs, ge, ge - gs, Encoding.UTF8.GetString(inputBytes, gs, ge - gs)));
                    }
                }

                matches.Add(new PlaygroundMatch(
                    count,
                    absStart,
                    absEnd,
                    absEnd - absStart,
                    byteToChar[absStart],
                    byteToChar[absEnd],
                    Encoding.UTF8.GetString(inputBytes, absStart, absEnd - absStart),
                    groups));

                if (!options.FindAll)
                {
                    break;
                }

                if (absEnd <= offset)
                {
                    offset = absEnd + 1;
                }
                else
                {
                    offset = absEnd;
                }
            }
        }

        var matchTime = sw.Elapsed;
        return new PlaygroundResult
        {
            Profile = playgroundProfile,
            ProfileId = profile.Id,
            DataId = profile.DataId,
            InputUnits = "Bytes (C locale)",
            ExecutionBackend = FormatBackend(compiled.ExecutionBackend, options.ExecutionMode),
            GroupCount = compiled.GroupCount,
            Matches = matches,
            Truncated = truncated,
            ReplacementNote = "POSIX regex.h defines regcomp/regexec/regerror without a replacement grammar.",
            SplitNote = "POSIX regex.h does not define a host split operation.",
            Notes = notes,
            CompileTime = compileTime,
            MatchTime = matchTime,
        };
    }

    private static PlaygroundResult RunRegularCore(
        string pattern,
        string input,
        PlaygroundOptions options,
        int maxMatches,
        long maxWork,
        TimeSpan timeout)
    {
        var flags = options.RegularCoreDotAll ? RegularCoreFlags.DotAll : RegularCoreFlags.None;
        var profile = new RegularCoreProfile(options.RegularCoreMode, flags);
        var inputKind = options.RegularCoreMode switch
        {
            RegularCoreMode.RawBytes => RegexInputKind.Bytes,
            RegularCoreMode.UnicodeScalars when options.RegularCoreUtf8 => RegexInputKind.Utf8,
            _ => RegexInputKind.Utf16,
        };
        var units = inputKind switch
        {
            RegexInputKind.Utf8 => "UTF-8 bytes",
            RegexInputKind.Bytes => "Raw bytes",
            _ => "UTF-16 code units",
        };

        var compileOptions = new RegexCompileOptions(
            inputKind: inputKind,
            executionMode: options.ExecutionMode,
            defaultMatchLimits: new RegexMatchLimits(maxWork: maxWork));

        var sw = Stopwatch.StartNew();
        if (!RegexPattern.TryParse(pattern.AsSpan(), profile, out var compiled, out var diagnostic, compileOptions))
        {
            return ErrorResult(PlaygroundProfile.RegularCore, profile.Id, profile.DataId, units, sw.Elapsed,
                FromDiagnostic("Syntax error", diagnostic));
        }

        var compileTime = sw.Elapsed;
        var matchOptions = new RegexMatchOptions
        {
            Timeout = timeout,
            Limits = new RegexMatchLimits(maxWork: maxWork),
        };

        var matches = new List<PlaygroundMatch>();
        var truncated = false;

        sw.Restart();
        using var workspace = compiled!.CreateWorkspace();
        var captures = new RegexCapture[compiled.GroupCount];

        if (inputKind == RegexInputKind.Utf16)
        {
            var startAt = 0;
            var count = 0;
            while (startAt <= input.Length)
            {
                var status = workspace.FindCaptures(input.AsSpan(), startAt, captures, out var range, matchOptions);
                if (status == RegexSearchStatus.NoMatch)
                {
                    break;
                }

                if (status != RegexSearchStatus.Match)
                {
                    return ErrorResult(PlaygroundProfile.RegularCore, profile.Id, profile.DataId, units, compileTime,
                        FromExecutionFailure(workspace.LastFailure), sw.Elapsed);
                }

                if (count >= maxMatches)
                {
                    truncated = true;
                    break;
                }

                count++;
                matches.Add(BuildGenericCharMatch(count, input, range, captures));
                if (!options.FindAll)
                {
                    break;
                }

                var next = range.Index + range.Length;
                startAt = next <= startAt
                    ? (options.RegularCoreMode == RegularCoreMode.UnicodeScalars ? AdvanceUtf16Scalar(input, next) : next + 1)
                    : next;
            }
        }
        else
        {
            var inputBytes = Encoding.UTF8.GetBytes(input);
            var byteToChar = BuildUtf8ByteToCharMap(input, inputBytes.Length);
            var startAt = 0;
            var count = 0;
            while (startAt <= inputBytes.Length)
            {
                var status = workspace.FindCaptures(inputBytes, startAt, captures, out var range, matchOptions);
                if (status == RegexSearchStatus.NoMatch)
                {
                    break;
                }

                if (status != RegexSearchStatus.Match)
                {
                    return ErrorResult(PlaygroundProfile.RegularCore, profile.Id, profile.DataId, units, compileTime,
                        FromExecutionFailure(workspace.LastFailure), sw.Elapsed);
                }

                if (count >= maxMatches)
                {
                    truncated = true;
                    break;
                }

                count++;
                var groups = new List<PlaygroundGroup>(captures.Length);
                for (var g = 0; g < captures.Length; g++)
                {
                    var c = captures[g];
                    var text = c.Participated ? Encoding.UTF8.GetString(inputBytes, c.Index, c.Length) : "";
                    groups.Add(new PlaygroundGroup(g, null, c.Participated, c.Index, c.Index + c.Length, c.Length, text));
                }

                matches.Add(new PlaygroundMatch(
                    count,
                    range.Index,
                    range.Index + range.Length,
                    range.Length,
                    byteToChar[range.Index],
                    byteToChar[range.Index + range.Length],
                    Encoding.UTF8.GetString(inputBytes, range.Index, range.Length),
                    groups));

                if (!options.FindAll)
                {
                    break;
                }

                var next = range.Index + range.Length;
                startAt = next <= startAt
                    ? (inputKind == RegexInputKind.Utf8 ? AdvanceUtf8Scalar(inputBytes, next) : next + 1)
                    : next;
            }
        }

        var matchTime = sw.Elapsed;
        return new PlaygroundResult
        {
            Profile = PlaygroundProfile.RegularCore,
            ProfileId = profile.Id,
            DataId = profile.DataId,
            InputUnits = units,
            ExecutionBackend = FormatBackend(compiled.ExecutionBackend, options.ExecutionMode),
            GroupCount = compiled.GroupCount,
            Matches = matches,
            Truncated = truncated,
            ReplacementNote = "RegularCore is a minimal linear-time regular subset without replacement.",
            SplitNote = "RegularCore does not define a host split operation.",
            Notes = ["RegularCore v1 supports ordered alternation, classes, greedy/lazy quantifiers, and numbered captures — no lookaround or backreferences."],
            CompileTime = compileTime,
            MatchTime = matchTime,
        };
    }

    private static PlaygroundResult RunDotNet(
        string pattern,
        string input,
        string replacement,
        PlaygroundOptions options,
        PlaygroundView view,
        int maxMatches,
        TimeSpan timeout)
    {
        var regexOptions = RegexOptions.None;
        if (options.DotNetIgnoreCase)
        { regexOptions |= RegexOptions.IgnoreCase; }
        if (options.DotNetMultiline)
        { regexOptions |= RegexOptions.Multiline; }
        if (options.DotNetSingleline)
        { regexOptions |= RegexOptions.Singleline; }
        if (options.DotNetIgnorePatternWhitespace)
        { regexOptions |= RegexOptions.IgnorePatternWhitespace; }
        if (options.DotNetExplicitCapture)
        { regexOptions |= RegexOptions.ExplicitCapture; }
        if (options.DotNetRightToLeft)
        { regexOptions |= RegexOptions.RightToLeft; }
        if (options.DotNetCultureInvariant)
        { regexOptions |= RegexOptions.CultureInvariant; }
        if (options.DotNetEcmaScript)
        { regexOptions |= RegexOptions.ECMAScript; }
        if (options.DotNetNonBacktracking)
        { regexOptions |= RegexOptions.NonBacktracking; }

        var profileId = $"System.Text.RegularExpressions.Regex (.NET {Environment.Version.Major}.{Environment.Version.Minor})";
        var dataId = options.DotNetCultureInvariant ? "InvariantCulture (.NET Unicode)" : "CurrentCulture (.NET Unicode)";
        var backend = options.DotNetNonBacktracking ? "BCL NonBacktracking" : "BCL Interpreted";

        var sw = Stopwatch.StartNew();
        Regex regex;
        try
        {
            regex = new Regex(pattern, regexOptions, timeout);
        }
        catch (System.Text.RegularExpressions.RegexParseException ex)
        {
            return ErrorResult(PlaygroundProfile.DotNet, profileId, dataId, "UTF-16 code units", sw.Elapsed,
                new PlaygroundDiagnostic(".NET RegexParseException", ex.Error.ToString(), ex.Message, ex.Offset, 1, "Utf16CodeUnits"));
        }
        catch (ArgumentException ex)
        {
            return ErrorResult(PlaygroundProfile.DotNet, profileId, dataId, "UTF-16 code units", sw.Elapsed,
                new PlaygroundDiagnostic(".NET Regex option error", "InvalidOptions", ex.Message));
        }

        var compileTime = sw.Elapsed;
        var groupNumbers = regex.GetGroupNumbers();
        var namedGroups = new List<string>();
        foreach (var number in groupNumbers)
        {
            if (number == 0)
            {
                continue;
            }

            var name = regex.GroupNameFromNumber(number);
            if (!string.IsNullOrEmpty(name) && name != number.ToString())
            {
                namedGroups.Add($"{name} (#{number})");
            }
        }

        var matches = new List<PlaygroundMatch>();
        var truncated = false;
        string? replaceOutput = null;
        string? replaceNote = null;
        IReadOnlyList<string>? splitItems = null;

        sw.Restart();
        try
        {
            if (options.FindAll)
            {
                var count = 0;
                foreach (Match m in regex.Matches(input))
                {
                    if (count >= maxMatches)
                    {
                        truncated = true;
                        break;
                    }

                    count++;
                    matches.Add(BuildDotNetMatch(count, regex, groupNumbers, m));
                }
            }
            else
            {
                var m = regex.Match(input);
                if (m.Success)
                {
                    matches.Add(BuildDotNetMatch(1, regex, groupNumbers, m));
                }
            }

            if (view == PlaygroundView.Replace || replacement.Length > 0)
            {
                replaceOutput = options.FindAll
                    ? regex.Replace(input, replacement)
                    : regex.Replace(input, replacement, count: 1);
                replaceNote = options.FindAll
                    ? "Replaced all matches using .NET replacement syntax ($0, $1, ${name}, $&, $`, $', $$)."
                    : "Replaced first match (enable Find all matches to replace every match).";
            }

            if (view == PlaygroundView.Split)
            {
                splitItems = regex.Split(input, count: maxMatches);
            }
        }
        catch (RegexMatchTimeoutException ex)
        {
            return ErrorResult(PlaygroundProfile.DotNet, profileId, dataId, "UTF-16 code units", compileTime,
                new PlaygroundDiagnostic(".NET timeout", "TimedOut", $"Matching exceeded the {ex.MatchTimeout.TotalMilliseconds:0} ms playground timeout."), sw.Elapsed);
        }

        var matchTime = sw.Elapsed;
        return new PlaygroundResult
        {
            Profile = PlaygroundProfile.DotNet,
            ProfileId = profileId,
            DataId = dataId,
            InputUnits = "UTF-16 code units",
            ExecutionBackend = backend,
            GroupCount = groupNumbers.Length,
            NamedGroups = namedGroups,
            Matches = matches,
            Truncated = truncated,
            ReplacementOutput = replaceOutput,
            ReplacementNote = replaceNote,
            SplitItems = splitItems,
            Notes = ["Executed directly by .NET's System.Text.RegularExpressions.Regex for comparison alongside GregsEx profiles."],
            CompileTime = compileTime,
            MatchTime = matchTime,
        };
    }

    private static PlaygroundMatch BuildDotNetMatch(int index, Regex regex, int[] groupNumbers, Match match)
    {
        var groups = new List<PlaygroundGroup>(groupNumbers.Length);
        foreach (var num in groupNumbers)
        {
            var g = match.Groups[num];
            var rawName = num == 0 ? null : regex.GroupNameFromNumber(num);
            var displayName = rawName is not null && rawName != num.ToString() ? rawName : null;
            groups.Add(g.Success
                ? new PlaygroundGroup(num, displayName, true, g.Index, g.Index + g.Length, g.Length, g.Value)
                : new PlaygroundGroup(num, displayName, false, 0, 0, 0, ""));
        }

        return new PlaygroundMatch(
            index,
            match.Index,
            match.Index + match.Length,
            match.Length,
            match.Index,
            match.Index + match.Length,
            match.Value,
            groups);
    }

    private static PlaygroundMatch BuildGenericCharMatch(int index, string input, RegexMatchRange range, RegexCapture[] captures)
    {
        var groups = new List<PlaygroundGroup>(captures.Length);
        for (var g = 0; g < captures.Length; g++)
        {
            var c = captures[g];
            var text = c.Participated ? input.Substring(c.Index, c.Length) : "";
            groups.Add(new PlaygroundGroup(g, null, c.Participated, c.Index, c.Index + c.Length, c.Length, text));
        }

        return new PlaygroundMatch(
            index,
            range.Index,
            range.Index + range.Length,
            range.Length,
            range.Index,
            range.Index + range.Length,
            input.Substring(range.Index, range.Length),
            groups);
    }

    private static PlaygroundResult ErrorResult(
        PlaygroundProfile profile,
        string profileId,
        string dataId,
        string units,
        TimeSpan compileTime,
        PlaygroundDiagnostic error,
        TimeSpan matchTime = default) => new()
        {
            Profile = profile,
            ProfileId = profileId,
            DataId = dataId,
            InputUnits = units,
            Error = error,
            CompileTime = compileTime,
            MatchTime = matchTime,
        };

    private static PlaygroundDiagnostic FromDiagnostic(string kind, RegexDiagnostic d) =>
        new(kind, d.Code.ToString(), d.Message ?? d.Code.ToString(), d.Offset, d.Length, d.LocationUnit.ToString());

    private static PlaygroundDiagnostic FromExecutionFailure(RegexExecutionFailure failure) =>
        new("Execution failure", failure.Code.ToString(),
            $"{failure.Code} at offset {failure.Offset} (work consumed: {failure.WorkConsumed:N0}).",
            failure.Offset);

    private static PlaygroundDiagnostic FromPcre2Failure(Pcre2MatchResult result)
    {
        if (result.Failure.Code != RegexExecutionFailureCode.None)
        {
            return FromExecutionFailure(result.Failure);
        }

        var errorName = Enum.IsDefined((Pcre2ErrorCode)result.NativeReturnCode)
            ? ((Pcre2ErrorCode)result.NativeReturnCode).ToString()
            : result.NativeReturnCode.ToString();
        return new PlaygroundDiagnostic($"PCRE2 {result.Status}", errorName,
            $"PCRE2 match returned {result.Status} ({errorName}, code {result.NativeReturnCode}).");
    }

    private static string FormatBackend(RegexExecutionBackend backend, RegexExecutionMode mode) =>
        mode == RegexExecutionMode.Auto ? $"{backend} (Auto)" : $"{backend} (Reference)";

    private static int AdvanceUtf16Scalar(string input, int index)
    {
        if (index >= input.Length)
        {
            return index + 1;
        }

        return char.IsHighSurrogate(input[index]) && index + 1 < input.Length && char.IsLowSurrogate(input[index + 1])
            ? index + 2
            : index + 1;
    }

    private static int AdvanceUtf8Scalar(byte[] bytes, int index)
    {
        if (index >= bytes.Length)
        {
            return index + 1;
        }

        var b = bytes[index];
        var len = b < 0x80 ? 1 : (b & 0xE0) == 0xC0 ? 2 : (b & 0xF0) == 0xE0 ? 3 : (b & 0xF8) == 0xF0 ? 4 : 1;
        return Math.Min(bytes.Length + 1, index + len);
    }

    /// <summary>Builds a map from UTF-8 byte offset [0..byteLength] to UTF-16 char offset [0..input.Length].</summary>
    private static int[] BuildUtf8ByteToCharMap(string input, int byteLength)
    {
        var map = new int[byteLength + 1];
        var byteOffset = 0;
        var charIndex = 0;
        while (charIndex < input.Length)
        {
            int charStep;
            int byteStep;
            if (char.IsHighSurrogate(input[charIndex]) && charIndex + 1 < input.Length && char.IsLowSurrogate(input[charIndex + 1]))
            {
                charStep = 2;
                byteStep = 4;
            }
            else
            {
                charStep = 1;
                var ch = input[charIndex];
                byteStep = ch < 0x80 ? 1 : ch < 0x800 ? 2 : 3;
            }

            for (var k = 0; k < byteStep && byteOffset + k <= byteLength; k++)
            {
                map[byteOffset + k] = charIndex;
            }

            byteOffset += byteStep;
            charIndex += charStep;
        }

        for (var k = byteOffset; k <= byteLength; k++)
        {
            map[k] = input.Length;
        }

        return map;
    }
}
