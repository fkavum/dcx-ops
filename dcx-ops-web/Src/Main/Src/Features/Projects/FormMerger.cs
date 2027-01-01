using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Projects;

/// <summary>
/// Puts the fields of a form over what is stored. Of an object only the fields that are sent change; null or "" removes one. A list that is
/// sent replaces the list, and its entries go over the stored ones of the same name in the same way. So fields that this version does not know
/// stay, and a masked secret that comes back keeps its value.
/// </summary>
public sealed class FormMerger
{
    /// <summary>What the entries of a list are found by.</summary>
    private static readonly Dictionary<Type, string> Keys = new()
    {
        [typeof(EnvironmentConfig)] = "name",
        [typeof(EndpointConfig)] = "name",
        [typeof(ServiceConfig)] = "name",
        [typeof(ServiceEnvironmentConfig)] = "environment",
        [typeof(LogSourceConfig)] = "name",
        [typeof(LogAlertConfig)] = "name",
        [typeof(ServiceStartConfig)] = "mode",
        [typeof(StartModeConfig)] = "id",
        [typeof(ScriptConfig)] = "id",
        [typeof(ScriptArgConfig)] = "name",
        [typeof(RepoConfig)] = "folder",
    };

    /// <summary>Spaces at the ends of these may be meant.</summary>
    private static readonly HashSet<string> Untrimmed = ["format", "default", "shell", "separator", "pattern", "ignore"];

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>In an entry of "args": the name it had, so that a form can send a new one together with everything else.</summary>
    private const string OldName = "was";

    public List<FieldError> Errors { get; } = [];

    /// <summary>Arguments of a script that were sent with <see cref="OldName"/>: old name to new.</summary>
    public Dictionary<string, string> RenamedArgs { get; } = [];

    public static JsonObject NewObject() => new(NodeOptions);

    public static JsonObject ParseObject(string json) => JsonNode.Parse(
        json, NodeOptions, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? throw new JsonException("The file holds no object.");

    /// <summary>Null for a type that is no entry of a list.</summary>
    public static string? KeyOf(Type type) => Keys.GetValueOrDefault(type);

    /// <summary>The entry type of a list with names; null for any other property.</summary>
    public static Type? ItemTypeOf(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) && Keys.ContainsKey(type.GenericTypeArguments[0]) ? type.GenericTypeArguments[0] : null;

    public static bool IsObject(Type type) => type.IsClass && type != typeof(string) && !typeof(IEnumerable).IsAssignableFrom(type);

    public static JsonPropertyInfo? FindProperty(Type type, string name) =>
        AppJson.Options.GetTypeInfo(type).Properties.FirstOrDefault(property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static JsonObject? Find(JsonArray? list, string keyName, string key)
    {
        StringComparison comparison = keyName == "environment" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return list?.OfType<JsonObject>().FirstOrDefault(item => string.Equals(TextOf(item[keyName]), key, comparison));
    }

    public static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <param name="stored">Is not changed; null for something new.</param>
    /// <param name="at">Of this object in the form, for the messages.</param>
    public JsonObject Merge(Type type, JsonObject form, JsonObject? stored, string at = "")
    {
        var result = (JsonObject?)stored?.DeepClone() ?? NewObject();
        foreach ((string sent, JsonNode? value) in form)
        {
            string field = at.Length == 0 ? sent : $"{at}.{sent}";
            if (FindProperty(type, sent) is not { } property)
            {
                Error(field, "there is no field of this name");
                continue;
            }

            string name = property.Name;
            Type kind = property.PropertyType;
            if (value == null || (kind == typeof(string) && TextOf(value) is { } text && string.IsNullOrWhiteSpace(text)))
            {
                result.Remove(name);
            }
            else if (kind == typeof(Dictionary<string, string>))
            {
                result[name] = MergeSecrets(value, stored?[name] as JsonObject, field);
            }
            else if (ItemTypeOf(kind) is { } itemType)
            {
                result[name] = MergeList(itemType, value, stored?[name] as JsonArray, field);
            }
            else if (IsObject(kind))
            {
                if (value is JsonObject inner)
                {
                    result[name] = Merge(kind, inner, stored?[name] as JsonObject, field);
                }
                else
                {
                    Error(field, "must be an object");
                }
            }
            else if (Read(kind, value, field) is { } leaf)
            {
                result[name] = leaf is JsonValue && TextOf(leaf) is { } word && !Untrimmed.Contains(name) ? word.Trim() : leaf;
            }
        }

        return result;
    }

    private JsonNode? MergeList(Type itemType, JsonNode value, JsonArray? stored, string field)
    {
        if (value is not JsonArray items)
        {
            Error(field, "must be a list");
            return null;
        }

        string keyName = Keys[itemType];
        var result = new JsonArray();
        Dictionary<string, string> renamed = [];
        List<JsonObject> labels = []; // arguments that name another one, by a name that was not sent again
        for (int i = 0; i < items.Count; i++)
        {
            string at = $"{field}[{i}]";
            if (items[i] is not JsonObject item)
            {
                Error(at, "must be an object");
                continue;
            }

            string key = (item.FirstOrDefault(part => part.Key.Equals(keyName, StringComparison.OrdinalIgnoreCase)).Value is { } node ? TextOf(node) : null)?.Trim() ?? "";
            if (key.Length == 0)
            {
                Error($"{at}.{keyName}", "enter a name");
            }

            string storedKey = key;
            if (itemType == typeof(ScriptArgConfig) && TextOf(item[OldName]) is { } oldName)
            {
                item = (JsonObject)item.DeepClone();
                item.Remove(OldName);
                storedKey = oldName;
                RenamedArgs[oldName] = renamed[oldName] = key;
            }

            JsonObject merged = Merge(itemType, item, Find(stored, keyName, storedKey), at);
            result.Add(merged);
            if (itemType == typeof(ScriptArgConfig) && !item.Any(part => part.Key.Equals("host", StringComparison.OrdinalIgnoreCase)))
            {
                labels.Add(merged);
            }
        }

        foreach (JsonObject label in labels)
        {
            if (TextOf(label["host"]) is { } machine && renamed.TryGetValue(machine, out string? name))
            {
                label["host"] = name;
            }
        }

        return result;
    }

    private JsonNode? MergeSecrets(JsonNode value, JsonObject? stored, string field)
    {
        if (value is not JsonObject map)
        {
            Error(field, "must be an object with names and values");
            return null;
        }

        var result = new JsonObject();
        foreach ((string name, JsonNode? item) in map)
        {
            // The names are the user's, so their case counts.
            JsonNode? before = stored?.FirstOrDefault(part => part.Key == name).Value;
            if (item == null || TextOf(item) is not { } text)
            {
                Error(field, $"the value of \"{name}\" must be text");
            }
            else if (text != SecretMask.Mask)
            {
                result[name] = text;
            }
            else if (before != null)
            {
                result[name] = before.DeepClone();
            }
            else
            {
                Error(field, $"enter the value of \"{name}\"");
            }
        }

        return result;
    }

    private JsonNode? Read(Type type, JsonNode value, string field)
    {
        try
        {
            _ = value.Deserialize(type, AppJson.Options);
            return value is JsonArray { Count: > 0 } list && list.Contains(null) ? throw new JsonException() : value.DeepClone();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            Type inner = Nullable.GetUnderlyingType(type) ?? type;
            Error(field, 0 switch
            {
                _ when inner == typeof(int) => "must be a whole number",
                _ when inner == typeof(decimal) => "must be a number",
                _ when inner == typeof(bool) => "must be true or false",
                _ when inner == typeof(string) => "must be text",
                _ when inner == typeof(List<int>) => "must be a list of whole numbers",
                _ when inner == typeof(List<string>) => "must be a list of texts",
                _ when inner == typeof(List<EHostKind>) => "must be a list of local and remote",
                _ when inner.IsEnum => $"must be one of {string.Join(", ", Enum.GetNames(inner).Select(JsonNamingPolicy.CamelCase.ConvertName))}",
                _ => "cannot be read",
            });
            return null;
        }
    }

    private void Error(string field, string message) => Errors.Add(new FieldError(field, "", message));
}
