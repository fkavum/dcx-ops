using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;

namespace Main.Core.Config;

/// <summary>
/// Changes single parts of the config file's text. Everything else stays as the user wrote it: comments, order, layout and
/// fields this version does not know. Only comments inside a replaced section are lost.
/// </summary>
public static class ConfigText
{
    private static readonly JsonSerializerOptions WriteOptions =
        AppJson.Apply(new JsonSerializerOptions { WriteIndented = true, IgnoreReadOnlyProperties = true });

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>A copy of a top-level section; null when there is none.</summary>
    public static JsonNode? GetSection(string json, string name) => FindSection(Encoding.UTF8.GetBytes(json), name) is { } range
        ? JsonNode.Parse(Encoding.UTF8.GetBytes(json).AsSpan(range), NodeOptions, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
        : null;

    public static string SetSection(string json, string name, JsonNode value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        string newLine = json.Contains("\r\n") ? "\r\n" : "\n";
        string text = value.ToJsonString(WriteOptions).ReplaceLineEndings(newLine + "  ");
        if (FindSection(bytes, name) is { } range)
        {
            return Splice(bytes, range, text);
        }

        var reader = NewReader(bytes);
        reader.Read(); // {
        int start = (int)reader.BytesConsumed;
        reader.Read();
        bool isEmpty = reader.TokenType == JsonTokenType.EndObject;
        return Splice(bytes, start..start, $"{newLine}  {JsonSerializer.Serialize(name)}: {text}{(isEmpty ? newLine : ",")}");
    }

    /// <summary>Changes the fields that <paramref name="source"/> has; a null removes the field, unknown ones stay.</summary>
    public static void Merge(JsonObject target, object source)
    {
        foreach ((string name, JsonNode? value) in JsonSerializer.SerializeToNode(source, WriteOptions)!.AsObject().ToList())
        {
            if (value == null)
            {
                target.Remove(name);
            }
            else
            {
                target[name] = value.DeepClone();
            }
        }
    }

    /// <summary>Changes a reference: the text values of all properties called <paramref name="property"/>.</summary>
    /// <param name="section">Only inside this top-level section.</param>
    public static string ReplaceValues(string json, string property, string from, string to, string? section = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        Range? inside = section == null ? .. : FindSection(bytes, section);
        if (inside == null)
        {
            return json;
        }

        (int first, int length) = inside.Value.GetOffsetAndLength(bytes.Length);
        List<Range> found = [];
        var reader = NewReader(bytes);
        bool isProperty = false;
        while (reader.Read())
        {
            if (isProperty && reader.TokenType == JsonTokenType.String && reader.GetString() == from
                && reader.TokenStartIndex >= first && reader.BytesConsumed <= first + length)
            {
                found.Add((int)reader.TokenStartIndex..(int)reader.BytesConsumed);
            }

            isProperty = reader.TokenType == JsonTokenType.PropertyName && string.Equals(reader.GetString(), property, StringComparison.OrdinalIgnoreCase);
        }

        // From the end, so that the earlier positions stay right.
        foreach (Range range in Enumerable.Reverse(found))
        {
            bytes = Encoding.UTF8.GetBytes(Splice(bytes, range, JsonSerializer.Serialize(to, WriteOptions)));
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Where <paramref name="property"/> has this value, as "projects/my-app/scripts/build".</summary>
    public static IReadOnlyList<string> FindValues(string json, string property, string value)
    {
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        List<string> found = [];
        Search(document.RootElement, "");
        return found;

        void Search(JsonElement element, string path)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty item in element.EnumerateObject())
                {
                    if (string.Equals(item.Name, property, StringComparison.OrdinalIgnoreCase) && item.Value.ValueKind == JsonValueKind.String && item.Value.GetString() == value)
                    {
                        found.Add(path);
                    }

                    Search(item.Value, path.Length == 0 ? item.Name : $"{path}/{item.Name}");
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Search(item, $"{path}/{ConfigValidator.Label(item, index++)}");
                }
            }
        }
    }

    private static Range? FindSection(byte[] bytes, string name)
    {
        var reader = NewReader(bytes);
        reader.Read();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("The file holds no config object.");
        }

        Range? found = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool isIt = string.Equals(reader.GetString(), name, StringComparison.OrdinalIgnoreCase);
            reader.Read();
            int start = (int)reader.TokenStartIndex;
            reader.Skip();
            if (isIt)
            {
                found = start..(int)reader.BytesConsumed; // the last one counts, as it does when the file is loaded
            }
        }

        return found;
    }

    private static string Splice(byte[] bytes, Range range, string text) =>
        Encoding.UTF8.GetString([.. bytes.AsSpan(..range.Start.Value), .. Encoding.UTF8.GetBytes(text), .. bytes.AsSpan(range.End.Value..)]);

    private static Utf8JsonReader NewReader(byte[] bytes) =>
        new(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
}
