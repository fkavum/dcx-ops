using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Main.Core.Config;

/// <summary>
/// Takes the secrets of the config out of a text that leaves the app, e.g. a log line in a message: passwords, keys and tokens wherever they
/// are, and whatever stands behind "password=" and the like, known or not. "(using password: YES)" of MySQL stays.
/// </summary>
public static partial class SecretText
{
    /// <summary>Shorter ones are ordinary words, and would be found everywhere. Behind "password=" they are masked too.</summary>
    private const int MinLength = 6;

    [GeneratedRegex(@"(?i)(?<name>\b[\w.-]*(?:password|passwd|passphrase|pwd|secret|token|api[_-]?key|access[_-]?key)[\w-]*[""']?\s*[=:]\s*)(?!YES\b|NO\b)(?<value>""[^""]*""|'[^']*'|[^\s,;&}\]]+)")]
    private static partial Regex Assignment();

    /// <summary>"https://user:password@host".</summary>
    [GeneratedRegex(@"(?<=://[^\s/:@]*:)[^\s/@]+(?=@)")]
    private static partial Regex Login();

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY-----|\z)")]
    private static partial Regex PrivateKey();

    [GeneratedRegex(@"\b\d{6,}:[A-Za-z0-9_-]{30,}")]
    private static partial Regex BotToken();

    [GeneratedRegex("(?i)pass|pwd|secret|token|key|credential|auth")]
    private static partial Regex SecretName();

    // A config object is never changed, a new one is made instead, so one answer is kept for the last.
    private static Known? _last;

    private sealed record Known(AppConfig Config, IReadOnlyList<string> Secrets);

    public static string Mask(AppConfig config, string text)
    {
        if (text.Length == 0)
        {
            return text;
        }

        // The longest first: one may be part of another.
        foreach (string secret in SecretsOf(config))
        {
            text = text.Replace(secret, SecretMask.Mask, StringComparison.Ordinal);
        }

        text = PrivateKey().Replace(text, SecretMask.Mask);
        text = BotToken().Replace(text, SecretMask.Mask);
        text = Login().Replace(text, SecretMask.Mask);
        return Assignment().Replace(text, match => match.Groups["name"].Value + SecretMask.Mask);
    }

    private static IReadOnlyList<string> SecretsOf(AppConfig config)
    {
        if (_last is { } last && last.Config == config)
        {
            return last.Secrets;
        }

        HashSet<string> found = [], names = new(StringComparer.OrdinalIgnoreCase);
        Collect(config, found);
        // A password that is the name of something says nothing, and masking it would make every message unreadable.
        names.UnionWith(config.Projects.SelectMany(project => new[] { project.Id, project.Name }.Concat(project.Services.Select(service => service.Name)).Concat(project.Environments.Select(environment => environment.Name))));
        names.UnionWith(config.Hosts.SelectMany(host => new[] { host.Name, host.User ?? "" }));
        names.UnionWith(config.MysqlTargets.SelectMany(target => new[] { target.Name, target.Database, target.User }));
        List<string> secrets = found.Where(secret => !names.Contains(secret)).OrderByDescending(secret => secret.Length).ToList();
        _last = new Known(config, secrets);
        return secrets;
    }

    /// <summary>Every [Secret] value; of variables only those whose name says that they are one: the others are ports and modes.</summary>
    private static void Collect(object value, HashSet<string> found)
    {
        if (value is IEnumerable list)
        {
            foreach (object item in list)
            {
                if (item?.GetType().Namespace == typeof(AppConfig).Namespace)
                {
                    Collect(item!, found);
                }
            }

            return;
        }

        foreach (PropertyInfo property in value.GetType().GetProperties().Where(property => property.GetIndexParameters().Length == 0))
        {
            object? inner = property.GetValue(value);
            if (property.IsDefined(typeof(SecretAttribute)))
            {
                IEnumerable<string?> secrets = inner is Dictionary<string, string> map ? map.Where(item => SecretName().IsMatch(item.Key)).Select(item => item.Value) : [inner as string];
                found.UnionWith(secrets.OfType<string>().Select(secret => secret.Trim()).Where(secret => secret.Length >= MinLength && !secret.Contains(ConfigValidator.Placeholder)));
            }
            else if (inner is not (null or string) && (inner is IList || inner.GetType() is { IsClass: true } type && type.Namespace == typeof(AppConfig).Namespace))
            {
                Collect(inner, found);
            }
        }
    }
}
