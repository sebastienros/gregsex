using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GregsEx.Playground;

/// <summary>
/// Everything the playground shows: profile, pattern, input, replacement, active view, and options.
/// Serialized with a source-generated <see cref="JsonSerializerContext"/> into a Deflate + base64url URL fragment.
/// </summary>
public sealed record PlaygroundState
{
    /// <summary>The most bytes a state read from a URL may inflate to.</summary>
    public const int MaxStateLength = 1 << 20;

    [JsonPropertyName("pr")] public PlaygroundProfile Profile { get; init; }
    [JsonPropertyName("p")] public string Pattern { get; init; } = "";
    [JsonPropertyName("i")] public string Input { get; init; } = "";
    [JsonPropertyName("r")] public string Replacement { get; init; } = "";
    [JsonPropertyName("v")] public PlaygroundView View { get; init; }
    [JsonPropertyName("o")] public PlaygroundOptions Options { get; init; } = new();

    /// <summary>Encodes this state as a base64url Deflate URL fragment without the leading <c>#</c>.</summary>
    public string ToHash()
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(this, PlaygroundJsonContext.Default.PlaygroundState);
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            deflate.Write(json);
        }

        return Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    /// <summary>Decodes a state produced by <see cref="ToHash"/>, or returns <see langword="null"/> if invalid.</summary>
    public static PlaygroundState? FromHash(string? hash)
    {
        if (string.IsNullOrEmpty(hash))
        {
            return null;
        }

        var text = hash[0] == '#' ? hash[1..] : hash;
        if (text.Length == 0)
        {
            return null;
        }

        try
        {
            var base64 = new StringBuilder(text.Length + 3).Append(text).Replace('-', '+').Replace('_', '/');
            base64.Append('=', (4 - base64.Length % 4) % 4);
            using var deflate = new DeflateStream(new MemoryStream(Convert.FromBase64String(base64.ToString())), CompressionMode.Decompress);
            var buffer = new byte[MaxStateLength + 1];
            int length = 0, read;
            while (length < buffer.Length && (read = deflate.Read(buffer, length, buffer.Length - length)) > 0)
            {
                length += read;
            }

            if (length > MaxStateLength)
            {
                return null;
            }

            var state = JsonSerializer.Deserialize(buffer.AsSpan(0, length), PlaygroundJsonContext.Default.PlaygroundState);
            if (state is null || !Enum.IsDefined(state.Profile) || !Enum.IsDefined(state.View))
            {
                return null;
            }

            return state with { Options = state.Options ?? new PlaygroundOptions() };
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or JsonException)
        {
            return null;
        }
    }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(PlaygroundState))]
internal sealed partial class PlaygroundJsonContext : JsonSerializerContext;
