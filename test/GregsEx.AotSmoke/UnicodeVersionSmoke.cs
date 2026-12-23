using GregsEx;
using GregsEx.SourceGeneration;

internal static partial class UnicodeVersionSmoke
{
    [GeneratedPattern("(\uA7CE|a)+x", EcmaScriptFlags.IgnoreCase, UnicodeVersion = UnicodeVersion.Unicode17_0)]
    private static partial RegexPattern Ecma17();

    [GeneratedPattern("([\uA7CEa-[\\p{Cn}]])+x", GeneratedPatternFlavor.Xsd, UnicodeVersion = UnicodeVersion.Unicode17_0)]
    private static partial RegexPattern Xsd17();

    [GeneratedPattern("(\uA7CE|a)+x", XPathFlags.IgnoreCase, UnicodeVersion = UnicodeVersion.Unicode17_0)]
    private static partial RegexPattern XPath17();

    // U+1DF95, new in 18, takes two UTF-16 units and folds to U+00DF, which takes one.
    [GeneratedPattern("(\u00DF|a)+x", EcmaScriptFlags.IgnoreCase | EcmaScriptFlags.Unicode, UnicodeVersion = UnicodeVersion.Unicode18_0)]
    private static partial RegexPattern Ecma18();

    [GeneratedPattern("(\uA7DD|a)+x", XPathFlags.IgnoreCase, UnicodeVersion = UnicodeVersion.Unicode18_0)]
    private static partial RegexPattern XPath18();

    internal static void Run()
    {
        foreach (var version in new[] { UnicodeVersion.Unicode16_0, UnicodeVersion.Unicode17_0, UnicodeVersion.Unicode18_0 })
        {
            CheckLetter(version, "\U00010940", added: version >= UnicodeVersion.Unicode17_0);
            CheckLetter(version, "\U0003D000", added: version >= UnicodeVersion.Unicode18_0);
        }

        static void CheckLetter(UnicodeVersion version, string letter, bool added)
        {
            RegexProfile[] profiles =
            [
                new EcmaScriptProfile(EcmaScriptFlags.Unicode, version),
                new XsdProfile(version),
                new XPathProfile(unicodeVersion: version)
            ];
            foreach (var profile in profiles)
            {
                var pattern = RegexPattern.Parse(@"(\p{L})+x", profile, new(executionMode: RegexExecutionMode.Auto));
                Check(pattern.IsMatch(letter + "x") == added, $"{profile.Id}/{version} Auto");
                Check(pattern.Profile.DataId == profile.DataId, $"{profile.Id}/{version} identity");
                if (profile is XsdProfile or XPathProfile)
                {
                    using var workspace = RegexPattern.Parse(@"\p{L}", profile, new(RegexInputKind.Utf8)).CreateWorkspace();
                    var status = workspace.Find(System.Text.Encoding.UTF8.GetBytes(letter), 0, out var range);
                    Check(status == (added ? RegexSearchStatus.Match : RegexSearchStatus.NoMatch), $"{profile.Id}/{version} UTF-8 status");
                    Check(range == (added ? new RegexMatchRange(0, 4) : default), $"{profile.Id}/{version} UTF-8 offsets");
                }
            }
        }

        var ecma = Ecma17();
        Check(ecma.ExecutionBackend == RegexExecutionBackend.Compiled && ecma.IsMatch("\uA7CFx"), "Unicode17 generated ECMAScript casing");
        var xpath = XPath17();
        Check(xpath.ExecutionBackend == RegexExecutionBackend.Compiled && xpath.IsMatch("\uA7CFx"), "Unicode17 generated XPath casing");
        var xsd = Xsd17();
        Check(xsd.ExecutionBackend == RegexExecutionBackend.Compiled && xsd.IsMatch("\uA7CEx"), "Unicode17 generated XSD categories");
        Check(!RegexPattern.Parse("([\uA7CEa-[\\p{Cn}]])+x", new XsdProfile()).IsMatch("\uA7CEx"), "Unicode16 category unchanged");
        var ecma18 = Ecma18();
        Check(ecma18.ExecutionBackend == RegexExecutionBackend.Compiled && ecma18.IsMatch("\U0001DF95x"), "Unicode18 generated ECMAScript casing");
        var xpath18 = XPath18();
        Check(xpath18.ExecutionBackend == RegexExecutionBackend.Compiled && xpath18.IsMatch("\u0277x"), "Unicode18 generated XPath casing");
        Console.WriteLine("Unicode versions PASS (16/17/18 profiles, Auto, UTF-8 offsets, generated kernels)");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
