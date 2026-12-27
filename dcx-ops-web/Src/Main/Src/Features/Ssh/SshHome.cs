using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Ssh;

/// <summary>The files in the app's own ssh folder. A key is a pair of files called after it: "name" and "name.pub".</summary>
/// <param name="ConfiguredDefault">ssh.defaultKey of the config.</param>
public sealed record SshHome(string Dir, string? ConfiguredDefault = null)
{
    /// <summary>The only key there was before keys had names. Its files are where a key of this name belongs.</summary>
    public const string FirstKeyName = "id_dcx_ops";

    public string ConfigFile => Path.Combine(Dir, "config");
    public string KnownHostsFile => Path.Combine(Dir, "known_hosts");

    public static string DefaultDir => AppPaths.Expand(new SshConfig().Dir);

    public string KeyFile(string name) => Path.Combine(Dir, name);
    public string PublicKeyFile(string name) => KeyFile(name) + ".pub";

    /// <summary>The key for hosts that do not choose one; null when there is none, or several and none was chosen.</summary>
    public string? DefaultKey
    {
        get
        {
            if (!string.IsNullOrEmpty(ConfiguredDefault) && SshKeyName.FindProblem(ConfiguredDefault) == null)
            {
                return ConfiguredDefault;
            }

            if (File.Exists(KeyFile(FirstKeyName)))
            {
                return FirstKeyName;
            }

            IReadOnlyList<string> names = KeyNames();
            return names.Count == 1 ? names[0] : null;
        }
    }

    public string? KeyOf(HostConfig host) => string.IsNullOrEmpty(host.Key) ? DefaultKey : host.Key;

    public IReadOnlyList<string> KeyNames() => !Directory.Exists(Dir)
        ? []
        : Directory.GetFiles(Dir, "*.pub").Select(file => Path.GetFileNameWithoutExtension(file))
            .Where(name => SshKeyName.FindProblem(name) == null && File.Exists(KeyFile(name)))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();

    public static SshHome Of(AppConfig config)
    {
        string dir = Path.TrimEndingDirectorySeparator(AppPaths.Expand(config.Ssh.Dir, ConfigPaths.LocalRoot(config)));
        string own = AppPaths.Expand("~/.ssh");
        string target = Directory.Exists(dir) ? new DirectoryInfo(dir).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? dir : dir;
        if (IsInside(dir, own) || IsInside(target, own))
        {
            throw ApiException.BadRequest("ssh.dir in the config points into ~/.ssh, which belongs to this PC. Choose another folder, e.g. ~/.dcx-ops/ssh.");
        }

        return new SshHome(dir, config.Ssh.DefaultKey);
    }

    private static bool IsInside(string path, string parent) =>
        (path + Path.DirectorySeparatorChar).StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A key's name is a file name in the ssh folder, here and on export, and a word in the ssh config.</summary>
public static partial class SshKeyName
{
    private static readonly string[] Taken = ["config", "known_hosts", "authorized_keys", "environment", "rc"];

    // No dots: "x.pub", "x.part" and "x.old-…" are other files of the folder.
    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9_-]{0,63}$")]
    private static partial Regex Pattern();

    [GeneratedRegex("^(con|prn|aux|nul|com[0-9]|lpt[0-9])$", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsDevice();

    /// <summary>Null when it can be used.</summary>
    public static string? FindProblem(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return "Give the key a name.";
        }

        if (!Pattern().IsMatch(name))
        {
            return $"\"{name}\" cannot be a key's name: only letters, digits, '_' and '-', at most 64.";
        }

        return Taken.Contains(name, StringComparer.OrdinalIgnoreCase) || WindowsDevice().IsMatch(name) ? $"\"{name}\" has another meaning as a file name; choose another name." : null;
    }
}
