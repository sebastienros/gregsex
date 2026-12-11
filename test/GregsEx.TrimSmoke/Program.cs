using System.Runtime.CompilerServices;
using GregsEx;
using GregsEx.SourceGeneration;

internal static partial class Program
{
    [GeneratedPattern("((a)|b)+c")]
    private static partial RegexPattern GenCore();

    [GeneratedPattern("((a)|b)+c", EcmaScriptFlags.None)]
    private static partial RegexPattern GenEcma();

    [GeneratedPattern("((a)|b)+c", GeneratedPatternFlavor.Xsd)]
    private static partial RegexPattern GenXsd();

    [GeneratedPattern("((a)|b)+c", XPathFlags.IgnoreCase)]
    private static partial RegexPattern GenXPath();

    [GeneratedPattern("((a)|b)+c", Pcre2CompileFlags.None)]
    private static partial RegexPattern GenPcre2();

    private static int Main()
    {
        Console.WriteLine($"TrimSmoke: dynamicCode={RuntimeFeature.IsDynamicCodeSupported}");

        var autoOpts = new RegexCompileOptions(RegexInputKind.Utf16, RegexExecutionMode.Auto);
        var coreAuto = RegexPattern.Parse("((a)|b)+c", new RegularCoreProfile(), autoOpts);
        var ecmaAuto = RegexPattern.Parse("((a)|b)+c", new EcmaScriptProfile(), autoOpts);
        var xsdAuto = RegexPattern.Parse("((a)|b)+c", new XsdProfile(), autoOpts);
        var xpathAuto = RegexPattern.Parse("((a)|b)+c", new XPathProfile(XPathFlags.IgnoreCase), autoOpts);
        var pcre2Auto = RegexPattern.Parse("((a)|b)+c", new Pcre2Profile(), autoOpts);
        var posixAuto = PosixFunctions.Parse("a|ab"u8, new PosixProfile(PosixDialect.Extended), new(RegexInputKind.Bytes, RegexExecutionMode.Auto));

        // Auto runs interpreted kernels (no code is generated), trimmed or not: every Auto pattern reports the interpreter.
        foreach (var (name, auto) in new[] { ("RegularCore", coreAuto), ("EcmaScript", ecmaAuto), ("XSD", xsdAuto), ("XPath", xpathAuto), ("PCRE2", pcre2Auto) })
        {
            Check(auto.ExecutionBackend == RegexExecutionBackend.Interpreted, $"Trimmed Auto {name} expected Interpreted, got {auto.ExecutionBackend}");
            // A reusable workspace holds the kernels' stack, so this search runs the kernels.
            using var space = auto.CreateWorkspace();
            var groups = new RegexCapture[auto.GroupCount];
            var subject = name == "XSD" ? "ababc" : name == "XPath" ? "xx ABABC yy" : "xx ababc yy";
            Check(space.FindCaptures(subject, 0, groups, out var range) == RegexSearchStatus.Match
                && range.Length == 5 && groups[0].Participated, $"Trimmed Auto {name} kernel captures");
        }

        Check(posixAuto.ExecutionBackend == RegexExecutionBackend.Interpreted, "POSIX Auto should be Interpreted");
        Check(coreAuto.IsMatch("ababc") && !coreAuto.IsMatch("ababd"), "RegularCore Auto match");
        Check(ecmaAuto.IsMatch("ababc") && !ecmaAuto.IsMatch("ababd"), "ECMAScript Auto match");
        Check(xsdAuto.IsMatch("ababc") && !xsdAuto.IsMatch("ababd"), "XSD Auto match");
        Check(xpathAuto.IsMatch("ABABC") && !xpathAuto.IsMatch("ABABD"), "XPath Auto match");
        Check(pcre2Auto.IsMatch("ababc") && !pcre2Auto.IsMatch("ababd"), "PCRE2 Auto match");

        // [GeneratedPattern] always uses Compiled source-generated kernels even under PublishTrimmed=true!
        var gCore = GenCore();
        Check(gCore.ExecutionBackend == RegexExecutionBackend.Compiled && gCore.IsMatch("ababc"), "GenCore Compiled in TrimSmoke");
        var gEcma = GenEcma();
        Check(gEcma.ExecutionBackend == RegexExecutionBackend.Compiled && gEcma.IsMatch("ababc"), "GenEcma Compiled in TrimSmoke");
        var gXsd = GenXsd();
        Check(gXsd.ExecutionBackend == RegexExecutionBackend.Compiled && gXsd.IsMatch("ababc") && !gXsd.IsMatch("ababd"), "GenXsd Compiled in TrimSmoke");
        var gXPath = GenXPath();
        Check(gXPath.ExecutionBackend == RegexExecutionBackend.Compiled && gXPath.IsMatch("ABABC"), "GenXPath Compiled in TrimSmoke");
        var gPcre2 = GenPcre2();
        Check(gPcre2.ExecutionBackend == RegexExecutionBackend.Compiled && gPcre2.IsMatch("ababc"), "GenPcre2 Compiled in TrimSmoke");

        UnicodeVersionSmoke.Run();
        Console.WriteLine("TrimSmoke PASS (all Auto + GeneratedPattern verified)");
        return 0;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
