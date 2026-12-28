using System.Text.Json.Nodes;
using Main.Core.Config;

namespace Main.Features.Transfer;

/// <summary>
/// Copies of what is left out of an export: an S3 key may also be in a script's environment, for a script that uploads. Such a value
/// becomes the placeholder, which the other PC reports until it is filled in.
/// </summary>
public static class LeftOutParts
{
    public const string PrivateKeyMark = "PRIVATE KEY-----";

    /// <summary>Shorter ones are ordinary words, and would be found everywhere.</summary>
    private const int MinLength = 8;

    /// <summary>Changes the given trees. The answer names the places, never the values.</summary>
    public static IReadOnlyList<ReviewItem> Blank(JsonObject main, IReadOnlyList<ExportedProject> projects, IReadOnlyCollection<string> traces)
    {
        List<string> wanted = traces.Where(trace => trace.Length >= MinLength).ToList();
        List<ReviewItem> found = [];
        if (wanted.Count > 0)
        {
            Search(main, "");
            foreach (ExportedProject project in projects)
            {
                Search(project.Definition, $"projects/{project.Id}");
            }
        }

        return found;

        void Search(JsonNode? node, string where)
        {
            switch (node)
            {
                case JsonObject fields:
                    foreach ((string name, JsonNode? value) in fields.ToList())
                    {
                        string place = where.Length == 0 ? name : $"{where}/{name}";
                        if (IsTrace(value))
                        {
                            fields[name] = ConfigValidator.Placeholder;
                            Add(place);
                        }
                        else
                        {
                            Search(value, place);
                        }
                    }

                    break;
                case JsonArray items:
                    for (int i = 0; i < items.Count; i++)
                    {
                        string place = $"{where}/{(items[i] as JsonObject)?["id"] ?? (items[i] as JsonObject)?["name"] ?? i}";
                        if (IsTrace(items[i]))
                        {
                            items[i] = ConfigValidator.Placeholder;
                            Add(place);
                        }
                        else
                        {
                            Search(items[i], place);
                        }
                    }

                    break;
            }
        }

        bool IsTrace(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) && wanted.Any(text.Contains);

        void Add(string where) => found.Add(new ReviewItem(where, "", "held a key that is left out, so this value is left out too and has to be filled in there"));
    }
}
