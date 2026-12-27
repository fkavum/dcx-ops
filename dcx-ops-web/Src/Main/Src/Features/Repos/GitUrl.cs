using System.Text.RegularExpressions;
using Main.Core.Config;
using Main.Features.Ssh;

namespace Main.Features.Repos;

/// <summary>An address git reaches over ssh: "git@host:owner/repo.git" or "ssh://git@host:22/owner/repo.git".</summary>
/// <param name="Host">An address or an alias of the ssh config.</param>
/// <param name="Port">Null when the url has none; then the ssh config decides.</param>
public sealed partial record GitUrl(string? User, string Host, int? Port, string Path)
{
    [GeneratedRegex(@"^ssh://(?:([^@/]+)@)?([^:/]+)(?::(\d{1,5}))?/(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SshPattern();

    // At least two letters before the colon: "C:\repos\a" is a folder.
    [GeneratedRegex(@"^(?:([^@/\\:]+)@)?([^@/\\:]{2,}):(?!//)(.+)$")]
    private static partial Regex ScpPattern();

    /// <summary>Null for every other kind: https, a folder, file://.</summary>
    public static GitUrl? ParseSsh(string url)
    {
        url = url.Trim();
        if (SshPattern().Match(url) is { Success: true } ssh)
        {
            return new GitUrl(Text(ssh.Groups[1]), ssh.Groups[2].Value, ssh.Groups[3].Success ? int.Parse(ssh.Groups[3].Value) : null, ssh.Groups[4].Value);
        }

        return !url.Contains("://") && ScpPattern().Match(url) is { Success: true } scp
            ? new GitUrl(Text(scp.Groups[1]), scp.Groups[2].Value, null, scp.Groups[3].Value)
            : null;

        static string? Text(Group group) => group.Success ? group.Value : null;
    }

    /// <summary>The host of the config it leads to, by alias or by address; null when there is none.</summary>
    public HostConfig? FindHost(AppConfig config)
    {
        List<HostConfig> usable = UsableHosts(config);
        return usable.FirstOrDefault(host => host.Alias.Equals(Host, StringComparison.OrdinalIgnoreCase))
               ?? AliasRewrites(config).Where(rewrite => rewrite.Host.Address!.Equals(Host, StringComparison.OrdinalIgnoreCase) && rewrite.Host.Port == (Port ?? 22))
                   .Select(rewrite => rewrite.Host).FirstOrDefault();
    }

    /// <summary>
    /// What git replaces at the start of an address so that it goes through the alias, and with it the key, of the config:
    /// "git@github.com:" becomes "git@github.com-me:". Only for hosts of kind "git". Left out where two hosts have the same address and user, for
    /// nobody can tell which one is meant.
    /// </summary>
    public static IReadOnlyList<(string From, string To, HostConfig Host)> AliasRewrites(AppConfig config)
    {
        List<(string, string, HostConfig)> rewrites = [];
        foreach (IGrouping<string, HostConfig> same in UsableHosts(config).Where(host => host.Kind == EHostKind.Git).GroupBy(host => $"{host.User}@{host.Address}:{host.Port}", StringComparer.OrdinalIgnoreCase))
        {
            List<HostConfig> hosts = same.ToList();
            HostConfig host = hosts[0];
            if (hosts.Count > 1 || host.Alias.Equals(host.Address, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (host.Port == 22)
            {
                rewrites.Add(($"{host.User}@{host.Address}:", $"{host.User}@{host.Alias}:", host));
                rewrites.Add(($"ssh://{host.User}@{host.Address}/", $"ssh://{host.User}@{host.Alias}/", host));
            }

            rewrites.Add(($"ssh://{host.User}@{host.Address}:{host.Port}/", $"ssh://{host.User}@{host.Alias}/", host));
        }

        return rewrites;
    }

    /// <summary>Whether two addresses are the same repository, however they are written: alias or address, with or without ".git".</summary>
    public static bool IsSame(AppConfig config, string a, string b) => string.Equals(Key(config, a), Key(config, b), StringComparison.OrdinalIgnoreCase);

    private static string Key(AppConfig config, string url)
    {
        string text = url.Trim();
        if (ParseSsh(text) is { } ssh)
        {
            HostConfig? host = ssh.FindHost(config);
            text = $"{host?.Address ?? ssh.Host}:{host?.Port ?? ssh.Port ?? 22}/{ssh.Path.TrimStart('/')}";
        }

        text = text.TrimEnd('/');
        return text.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? text[..^4] : text;
    }

    private static List<HostConfig> UsableHosts(AppConfig config) =>
        config.Hosts.Where(host => host.Kind != EHostKind.Local && SshHosts.FindProblem(config, host) == null).ToList();
}
