using System.Text;
using System.Text.Json;

namespace CaptionStudio.App.Services.Workers;

/// <summary>
/// One message in the caption worker's newline-delimited JSON protocol.
/// </summary>
/// <param name="Kind">The message kind: hello, ready, caption, error, stop, hide or show.</param>
/// <param name="Token">The one-time worker token, when the message uses it.</param>
/// <param name="Text">The caption or error text, when the message uses it.</param>
/// <param name="TimeUtc">The caption timestamp, when the message uses it.</param>
public sealed record WorkerMessage(
    string? Kind,
    string? Token = null,
    string? Text = null,
    DateTime? TimeUtc = null)
{
    /// <summary>The largest valid line, in UTF-8 bytes, excluding its line ending.</summary>
    public const int MaxLineBytes = 64 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    /// <summary>
    /// Parses one protocol line. Malformed JSON, unknown kinds or fields, invalid
    /// field types, and lines over 64 KB return null.
    /// </summary>
    public static WorkerMessage? Parse(string? line)
    {
        if (line is null || Encoding.UTF8.GetByteCount(line) > MaxLineBytes)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? kind = null;
            string? token = null;
            string? text = null;
            DateTime? timeUtc = null;
            bool seenKind = false;
            bool seenToken = false;
            bool seenText = false;
            bool seenTimeUtc = false;

            foreach (JsonProperty property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case nameof(Kind):
                        if (seenKind || property.Value.ValueKind != JsonValueKind.String)
                        {
                            return null;
                        }

                        seenKind = true;
                        kind = property.Value.GetString();
                        break;
                    case nameof(Token):
                        if (seenToken || property.Value.ValueKind != JsonValueKind.String &&
                            property.Value.ValueKind != JsonValueKind.Null)
                        {
                            return null;
                        }

                        seenToken = true;
                        token = property.Value.ValueKind == JsonValueKind.Null
                            ? null
                            : property.Value.GetString();
                        break;
                    case nameof(Text):
                        if (seenText || property.Value.ValueKind != JsonValueKind.String &&
                            property.Value.ValueKind != JsonValueKind.Null)
                        {
                            return null;
                        }

                        seenText = true;
                        text = property.Value.ValueKind == JsonValueKind.Null
                            ? null
                            : property.Value.GetString();
                        break;
                    case nameof(TimeUtc):
                        if (seenTimeUtc || property.Value.ValueKind != JsonValueKind.String &&
                            property.Value.ValueKind != JsonValueKind.Null)
                        {
                            return null;
                        }

                        seenTimeUtc = true;
                        if (property.Value.ValueKind == JsonValueKind.Null)
                        {
                            timeUtc = null;
                        }
                        else if (!property.Value.TryGetDateTime(out DateTime parsed))
                        {
                            return null;
                        }
                        else
                        {
                            timeUtc = parsed;
                        }

                        break;
                    default:
                        return null;
                }
            }

            if (!seenKind || kind is not ("hello" or "ready" or "caption" or "error" or "stop" or "hide" or "show"))
            {
                return null;
            }

            // Each kind has a fixed shape. Required fields must be present and
            // fields that are unused by the kind must be null.
            bool validShape = kind switch
            {
                "hello" => !string.IsNullOrEmpty(token) && text is null && timeUtc is null,
                "ready" or "stop" or "hide" or "show" => token is null && text is null && timeUtc is null,
                "caption" => token is null && text is not null && timeUtc is not null,
                "error" => token is null && text is not null && timeUtc is null,
                _ => false,
            };
            if (!validShape)
            {
                return null;
            }

            return new WorkerMessage(kind, token, text, timeUtc);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            // GetString can reject a string containing an unpaired surrogate.
            return null;
        }
    }

    /// <summary>Serializes this message as one JSON object, without a line ending.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    /// <summary>Serializes this message as one UTF-8 protocol line.</summary>
    public string ToJsonLine() => ToJson() + "\n";
}
