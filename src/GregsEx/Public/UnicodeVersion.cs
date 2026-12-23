#nullable enable
namespace GregsEx;

/// <summary>Supported, explicitly versioned Unicode datasets. Members may be deprecated independently.</summary>
public enum UnicodeVersion
{
    /// <summary>Unicode 16.0.0, paired with Emoji 16.0 for ECMAScript.</summary>
    Unicode16_0 = 1600,
    /// <summary>Unicode 17.0.0, paired with Emoji 17.0 for ECMAScript.</summary>
    Unicode17_0 = 1700,
    /// <summary>Unicode 18.0.0, paired with Emoji 18.0 for ECMAScript.</summary>
    Unicode18_0 = 1800
}

internal static class UnicodeVersionPolicy
{
    internal static bool IsSupported(UnicodeVersion unicodeVersion) => unicodeVersion
        is UnicodeVersion.Unicode16_0 or UnicodeVersion.Unicode17_0 or UnicodeVersion.Unicode18_0;

    internal static void Validate(UnicodeVersion unicodeVersion)
    {
        if (!IsSupported(unicodeVersion))
        {
            throw new ArgumentOutOfRangeException(nameof(unicodeVersion));
        }
    }

    // The identities a profile and the data it binds must agree on.
    internal static string EcmaDataId(UnicodeVersion unicodeVersion) => unicodeVersion switch
    {
        UnicodeVersion.Unicode18_0 => "Unicode-18.0.0+Emoji-18.0",
        UnicodeVersion.Unicode17_0 => "Unicode-17.0.0+Emoji-17.0",
        _ => "Unicode-16.0.0+Emoji-16.0"
    };

    internal static string XmlDataId(UnicodeVersion unicodeVersion) => unicodeVersion switch
    {
        UnicodeVersion.Unicode18_0 => "Unicode-18.0.0+XML-1.0-5e",
        UnicodeVersion.Unicode17_0 => "Unicode-17.0.0+XML-1.0-5e",
        _ => "Unicode-16.0.0+XML-1.0-5e"
    };
}
