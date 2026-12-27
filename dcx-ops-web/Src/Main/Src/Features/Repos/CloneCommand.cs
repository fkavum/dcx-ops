using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Repos;

/// <summary>The git commands of a set up. They use the app's ssh config and key, and nothing of ~/.ssh.</summary>
public sealed class CloneCommand(AppConfig config, RepoConfig repo, string? sshConfigFile, bool isWindows)
{
    /// <summary>What git runs instead of "ssh"; it goes through a shell, hence the quotes. The same as "dcx git-setup" gives.</summary>
    private readonly string? _sshCommand = sshConfigFile == null
        ? null
        : $"ssh -F {Shell.Quote(isWindows ? sshConfigFile.Replace('\\', '/') : sshConfigFile)}";

    /// <summary>Only what a repository over ssh needs; its submodules may be over ssh when it is not.</summary>
    private bool UsesSsh => _sshCommand != null && (repo.Submodules || GitUrl.ParseSsh(repo.Url) != null);

    public ProcessSpec Clone(string target)
    {
        List<string> args = ["clone", "--progress"];
        if (!string.IsNullOrWhiteSpace(repo.Branch))
        {
            args.Add($"--branch={repo.Branch.Trim()}");
        }

        if (repo.Submodules)
        {
            args.Add("--recurse-submodules");
        }

        args.AddRange(["--", repo.Url.Trim(), target]);

        // As environment, because that reaches the submodules as well.
        List<(string Key, string Value)> settings = Settings().ToList();
        Dictionary<string, string?> env = new()
        {
            ["GIT_TERMINAL_PROMPT"] = "0", // nobody can answer
            ["GIT_CONFIG_COUNT"] = settings.Count.ToString(),
        };
        for (int i = 0; i < settings.Count; i++)
        {
            env[$"GIT_CONFIG_KEY_{i}"] = settings[i].Key;
            env[$"GIT_CONFIG_VALUE_{i}"] = settings[i].Value;
        }

        if (UsesSsh)
        {
            env["GIT_SSH_COMMAND"] = $"{_sshCommand} -o BatchMode=yes";
        }

        return new ProcessSpec("git", args) { Env = env };
    }

    /// <summary>Writes the same settings into the clone and its submodules, so that a plain "git pull" there works too.</summary>
    public IEnumerable<ProcessSpec> Configure(string target)
    {
        IEnumerable<(string Key, string Value)> settings = UsesSsh ? Settings().Prepend(("core.sshCommand", _sshCommand!)) : Settings();
        foreach ((string key, string value) in settings)
        {
            // --add: one alias may stand for several beginnings of an address.
            string[] set = key.StartsWith("url.") ? ["config", "--add", key, value] : ["config", key, value];
            yield return new ProcessSpec("git", ["-C", target, ..set]);
            if (repo.Submodules)
            {
                yield return new ProcessSpec("git", ["-C", target, "submodule", "--quiet", "foreach", "--recursive", "git", ..set]);
            }
        }
    }

    private IEnumerable<(string Key, string Value)> Settings()
    {
        if (isWindows)
        {
            yield return ("core.longpaths", "true");
        }

        if (UsesSsh)
        {
            foreach ((string from, string to, _) in GitUrl.AliasRewrites(config))
            {
                yield return ($"url.{to}.insteadOf", from);
            }
        }
    }
}
