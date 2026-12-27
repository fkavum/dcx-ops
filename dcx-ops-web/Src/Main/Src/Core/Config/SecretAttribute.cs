using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Main.Core.Common;

namespace Main.Core.Config;

/// <summary>On a string or string dictionary of the config: its values are replaced by asterisks in API answers.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SecretAttribute : Attribute;

public static class SecretMask
{
    public const string Mask = "********";

    /// <summary>Serializer options that mask every [Secret] property that has a value.</summary>
    public static readonly JsonSerializerOptions JsonOptions = AppJson.Apply(new JsonSerializerOptions
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { MaskSecrets } },
    });

    /// <summary>For a value that comes back from a form: the mask, or none at all, means "not changed".</summary>
    public static string? Restore(string? sent, string? stored) => sent is null or Mask ? stored : sent.Trim();

    private static void MaskSecrets(JsonTypeInfo type)
    {
        foreach (JsonPropertyInfo property in type.Properties)
        {
            if (property.AttributeProvider?.IsDefined(typeof(SecretAttribute), true) != true || property.Get is not { } get)
            {
                continue;
            }

            property.Get = target => get(target) switch
            {
                null => null,
                string text => text.Length == 0 ? text : Mask,
                Dictionary<string, string> map => map.ToDictionary(pair => pair.Key, _ => Mask),
                var other => throw new NotSupportedException($"[Secret] cannot mask {other.GetType()}"),
            };
        }
    }
}
