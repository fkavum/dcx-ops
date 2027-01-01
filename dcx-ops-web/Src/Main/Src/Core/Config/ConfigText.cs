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

    /// <summary>With the comma that belongs to it.</summary>
    public static string RemoveSection(string json, string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        if (FindSection(bytes, name) is not { } value)
        {
            return json;
        }

        int start = FindProperty(bytes, name), end = value.End.Value;
        int next = end;
        while (next < bytes.Length && char.IsWhiteSpace((char)bytes[next]))
        {
            next++;
        }

        int before = start - 1;
        while (before >= 0 && char.IsWhiteSpace((char)bytes[before]))
        {
            before--;
        }

        return next < bytes.Length && bytes[next] == ',' ? Splice(bytes, (before + 1)..(next + 1), "")
            : Splice(bytes, (bytes[before] == ',' ? before : before + 1)..end, "");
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
    /// <param name="ofType">Only in objects whose "type" is this: the "default" of an argument is a host only for one type.</param>
    /// <param name="exceptType">Not in objects whose "type" is this: "host" of an argument that passes a label names another argument.</param>
    /// <returns>The same text when there is nothing to change.</returns>
    public static string ReplaceValues(string json, string property, string from, string to, string? section = null, string? ofType = null, string? exceptType = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        Range? inside = section == null ? .. : FindSection(bytes, section);
        if (inside == null)
        {
            return json;
        }

        (int first, int length) = inside.Value.GetOffsetAndLength(bytes.Length);
        List<(Range Text, int Owner)> found = [];
        var reader = NewReader(bytes);
        bool isProperty = false, isType = false;
        int objects = 0;
        Stack<int> open = [];
        Dictionary<int, string?> types = []; // "type" may come after the property
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                open.Push(objects++);
            }
            else if (reader.TokenType == JsonTokenType.EndObject)
            {
                open.Pop();
            }
            else if (isType && reader.TokenType == JsonTokenType.String)
            {
                types[open.Peek()] = reader.GetString();
            }

            if (isProperty && reader.TokenType == JsonTokenType.String && reader.GetString() == from
                && reader.TokenStartIndex >= first && reader.BytesConsumed <= first + length)
            {
                found.Add(((int)reader.TokenStartIndex..(int)reader.BytesConsumed, open.Peek()));
            }

            isProperty = reader.TokenType == JsonTokenType.PropertyName && string.Equals(reader.GetString(), property, StringComparison.OrdinalIgnoreCase);
            isType = reader.TokenType == JsonTokenType.PropertyName && string.Equals(reader.GetString(), "type", StringComparison.OrdinalIgnoreCase);
            if (reader.TokenType == JsonTokenType.PropertyName && IsUserNames(reader.GetString()!))
            {
                reader.Skip();
            }
        }

        // From the end, so that the earlier positions stay right.
        foreach (Range range in found.Where(item => IsMeant(types.GetValueOrDefault(item.Owner), ofType, exceptType)).Select(item => item.Text).Reverse())
        {
            bytes = Encoding.UTF8.GetBytes(Splice(bytes, range, JsonSerializer.Serialize(to, WriteOptions)));
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>The same for a list of texts: "channels" of every "notify".</summary>
    public static string ReplaceItems(string json, string property, string from, string to)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        List<Range> found = [];
        var reader = NewReader(bytes);
        string? name = null;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.StartArray && string.Equals(name, property, StringComparison.OrdinalIgnoreCase))
            {
                int depth = reader.CurrentDepth;
                while (reader.Read() && reader.CurrentDepth > depth)
                {
                    if (reader.TokenType == JsonTokenType.String && reader.CurrentDepth == depth + 1 && reader.GetString() == from)
                    {
                        found.Add((int)reader.TokenStartIndex..(int)reader.BytesConsumed);
                    }

                    reader.TrySkip();
                }
            }

            name = reader.TokenType == JsonTokenType.PropertyName ? reader.GetString() : null;
            if (name != null && IsUserNames(name))
            {
                reader.Skip();
            }
        }

        foreach (Range range in Enumerable.Reverse(found))
        {
            bytes = Encoding.UTF8.GetBytes(Splice(bytes, range, JsonSerializer.Serialize(to, WriteOptions)));
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Where the list of texts <paramref name="property"/> holds this one, as "hosts/prod/notify".</summary>
    public static IReadOnlyList<string> FindItems(string json, string property, string value) => Find(json, property,
        item => item.ValueKind == JsonValueKind.Array && item.EnumerateArray().Any(entry => entry.ValueKind == JsonValueKind.String && entry.GetString() == value));

    /// <summary>Where <paramref name="property"/> has this value, as "projects/my-app/scripts/build".</summary>
    /// <param name="ofType">As for <see cref="ReplaceValues"/>.</param>
    /// <param name="exceptType">As for <see cref="ReplaceValues"/>.</param>
    public static IReadOnlyList<string> FindValues(string json, string property, string value, string? ofType = null, string? exceptType = null) =>
        Find(json, property, item => item.ValueKind == JsonValueKind.String && item.GetString() == value, ofType, exceptType);

    private static bool IsMeant(string? type, string? ofType, string? exceptType) =>
        (ofType == null || ofType.Equals(type, StringComparison.OrdinalIgnoreCase)) && (exceptType == null || !exceptType.Equals(type, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<string> Find(string json, string property, Func<JsonElement, bool> isIt, string? ofType = null, string? exceptType = null)
    {
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        List<string> found = [];
        Search(document.RootElement, "");
        return found;

        void Search(JsonElement element, string path)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                string? type = element.EnumerateObject().Where(item => item.Name.Equals("type", StringComparison.OrdinalIgnoreCase) && item.Value.ValueKind == JsonValueKind.String)
                    .Select(item => item.Value.GetString()).LastOrDefault();
                bool isMeant = IsMeant(type, ofType, exceptType);
                foreach (JsonProperty item in element.EnumerateObject())
                {
                    if (isMeant && string.Equals(item.Name, property, StringComparison.OrdinalIgnoreCase) && isIt(item.Value))
                    {
                        found.Add(path);
                    }

                    if (!IsUserNames(item.Name))
                    {
                        Search(item.Value, path.Length == 0 ? item.Name : $"{path}/{item.Name}");
                    }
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

    /// <summary>The names in it are the user's, not fields: an environment variable may be called "host".</summary>
    private static bool IsUserNames(string property) => property.Equals("env", StringComparison.OrdinalIgnoreCase);

    private static int FindProperty(byte[] bytes, string name)
    {
        int found = -1;
        var reader = NewReader(bytes);
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            found = string.Equals(reader.GetString(), name, StringComparison.OrdinalIgnoreCase) ? (int)reader.TokenStartIndex : found;
            reader.Read();
            reader.Skip();
        }

        return found;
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
