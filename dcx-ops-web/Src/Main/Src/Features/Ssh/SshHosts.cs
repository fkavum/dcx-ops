using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Ssh;

/// <summary>Which hosts of the config can be used with ssh.</summary>
public static partial class SshHosts
{
    // These values end up in an ssh config file and on command lines: no spaces, quotes, wildcards or leading dash.
    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9_.-]*$")]
    private static partial Regex WordPattern();

    [GeneratedRegex("^[A-Za-z0-9:][A-Za-z0-9_.:-]*$")]
    private static partial Regex AddressPattern();

    public static HostConfig RequireSshHost(this AppConfig config, string name)
    {
        HostConfig host = config.FindHost(name) ?? throw ApiException.NotFound($"Host \"{name}\" is not in the config.");
        return FindProblem(config, host) is { } problem ? throw ApiException.BadRequest($"Host \"{name}\": {problem}.") : host;
    }

    /// <summary>Null when the host is usable.</summary>
    public static string? FindProblem(AppConfig config, HostConfig host)
    {
        if (host.Kind == EHostKind.Local)
        {
            return "is this PC, there is nothing to connect to";
        }

        if (!WordPattern().IsMatch(host.Alias))
        {
            return $"the alias \"{host.Alias}\" may only hold letters, digits, '.', '_' and '-' (set sshAlias)";
        }

        foreach ((string field, string? value, Regex pattern) in new[] { ("address", host.Address, AddressPattern()), ("user", host.User, WordPattern()) })
        {
            if (string.IsNullOrEmpty(value) || value.Contains(ConfigValidator.Placeholder))
            {
                return $"{field} is not set in the config yet";
            }

            if (!pattern.IsMatch(value))
            {
                return $"{field} \"{value}\" has characters that are not allowed";
            }
        }

        if (host.Port is < 1 or > 65535)
        {
            return $"port {host.Port} is not valid";
        }

        if (!string.IsNullOrEmpty(host.Key) && SshKeyName.FindProblem(host.Key) is { } keyProblem)
        {
            return $"key: {keyProblem.TrimEnd('.')}";
        }

        HostConfig first = config.Hosts.First(other => other.Kind != EHostKind.Local && other.Alias.Equals(host.Alias, StringComparison.OrdinalIgnoreCase));
        return ReferenceEquals(first, host) ? null : $"the alias \"{host.Alias}\" is already used by host \"{first.Name}\"";
    }
}
