using System.Text;
using Main.Core.Config;

namespace Main.Features.Ssh;

/// <summary>The app's ssh config, made from the hosts in the app config.</summary>
public static class SshConfigText
{
    public static string Generate(AppConfig config, SshHome home)
    {
        var text = new StringBuilder("# Written by DCX Ops from \"hosts\" in its config file. Changes made here are overwritten.\n\n");
        List<string> aliases = [];
        foreach (HostConfig host in config.Hosts.Where(host => host.Kind != EHostKind.Local))
        {
            if (SshHosts.FindProblem(config, host) is not null)
            {
                continue; // shown on General / Hosts
            }

            text.Append($"Host {host.Alias}\n    HostName {host.Address}\n    Port {host.Port}\n    User {host.User}\n    IdentityFile {KeyFile(home.KeyOf(host))}\n\n");
            aliases.Add(host.Alias);
        }

        // ssh collects every IdentityFile that applies instead of taking the first, so the hosts above are left out here:
        // otherwise they would be offered the default key as well.
        text.Append($"Host *{string.Concat(aliases.Select(alias => $" !{alias}"))}\n    IdentityFile {KeyFile(home.DefaultKey)}\n\n");

        // The first value ssh finds wins, so the common part comes last.
        text.Append($"""
            Host *
                IdentitiesOnly yes
                IdentityAgent none
                UserKnownHostsFile {Quote(home.KnownHostsFile)}
                StrictHostKeyChecking yes
                UpdateHostKeys no
                ConnectTimeout 10
                ServerAliveInterval 30
                ServerAliveCountMax 4
                IgnoreUnknown WarnWeakCrypto
                WarnWeakCrypto no

            """.ReplaceLineEndings("\n"));
        return text.ToString();

        // Without a line ssh would take the keys in ~/.ssh.
        string KeyFile(string? key) => key == null ? "none" : Quote(home.KeyFile(key));
    }

    /// <summary>ssh expands % in these paths, and takes a backslash inside quotes for an escape.</summary>
    private static string Quote(string path) =>
        '"' + (OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path).Replace("%", "%%") + '"';
}
