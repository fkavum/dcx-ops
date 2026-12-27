using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Main.Core.Common;

/// <summary>One JSON dialect everywhere: camelCase names, camelCase enum strings, comments allowed when reading.</summary>
public static class AppJson
{
    public static readonly JsonSerializerOptions Options = Apply(new JsonSerializerOptions());
    public static readonly JsonSerializerOptions Indented = Apply(new JsonSerializerOptions { WriteIndented = true });

    public static JsonSerializerOptions Apply(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.PropertyNameCaseInsensitive = true;
        options.ReadCommentHandling = JsonCommentHandling.Skip;
        options.AllowTrailingCommas = true;
        options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
