using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Core.Documents;

internal sealed partial class JsonDocumentCodec : LocalizationDocumentCodec
{
    public override DocumentFormatInfo FormatInfo { get; } = new("json", ["json", "arb"], true, true);

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z_0-9-]*$")]
    private static partial Regex SimpleKey();

    protected override IReadOnlyList<Slice> Read(string text, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });
        var slices = new List<Slice>();
        var byteOffset = 0;
        var charOffset = 0;
        try
        {
            if (!reader.Read())
                throw new JsonException("A JSON value is required.");
            ReadValue(ref reader, "", bytes, slices, ref byteOffset, ref charOffset, token);
            reader.Read();
        }
        catch (JsonException error)
        {
            throw new CommandException("invalid_json", error.Message);
        }
        return slices;
    }

    private static void ReadValue(ref Utf8JsonReader reader, string path, byte[] bytes, List<Slice> slices,
        ref int byteOffset, ref int charOffset, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                var descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
                var properties = new List<(string Key, int SliceIndex)>();
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    token.ThrowIfCancellationRequested();
                    var key = reader.GetString()!;
                    reader.Read();
                    if (key.StartsWith('@'))
                    {
                        using var metadata = JsonDocument.ParseValue(ref reader);
                        if (metadata.RootElement.ValueKind == JsonValueKind.Object
                            && metadata.RootElement.TryGetProperty("description", out var description)
                            && description.ValueKind == JsonValueKind.String
                            && description.GetString() is { } value && !string.IsNullOrWhiteSpace(value))
                            descriptions[key[1..]] = value.Trim();
                        continue;
                    }

                    if (reader.TokenType == JsonTokenType.String)
                        properties.Add((key, slices.Count));
                    var childPath = SimpleKey().IsMatch(key)
                        ? (path.Length == 0 ? key : $"{path}.{key}")
                        : $"{path}[{JsonSerializer.Serialize(key)}]";
                    ReadValue(ref reader, childPath, bytes, slices, ref byteOffset, ref charOffset, token);
                }
                foreach (var (key, index) in properties)
                {
                    if (descriptions.TryGetValue(key, out var description))
                        slices[index] = slices[index] with { Location = $"{slices[index].Location} \u00b7 {description}" };
                }
                break;
            case JsonTokenType.StartArray:
                var item = 0;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    ReadValue(ref reader, $"{path}[{item++}]", bytes, slices, ref byteOffset, ref charOffset, token);
                break;
            case JsonTokenType.String:
                var start = (int)reader.TokenStartIndex;
                var end = (int)reader.BytesConsumed;
                charOffset += Encoding.UTF8.GetCharCount(bytes.AsSpan(byteOffset, start - byteOffset));
                var length = Encoding.UTF8.GetCharCount(bytes.AsSpan(start, end - start));
                slices.Add(new(charOffset, charOffset + length, reader.GetString()!, path.Length == 0 ? "$" : path));
                charOffset += length;
                byteOffset = end;
                break;
        }
    }

    protected override string Render(string text, string raw, string style) => JsonSerializer.Serialize(text);
}
