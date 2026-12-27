using System.Text.RegularExpressions;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh.Alias;

/// <summary>One file that gets a block, and what the block defines.</summary>
public sealed record AliasTarget(string Path, EAliasSyntax Syntax, IReadOnlyList<(string Name, string Program)> Aliases);

/// <summary>One shell of this PC: the files its alias goes to.</summary>
/// <param name="Files">Every startup file that may have a block, from now or from earlier.</param>
/// <param name="ReadFiles">The files where the user may have defined the name himself.</param>
/// <param name="IsUsed">By the user, as far as can be seen.</param>
public sealed record ShellSetup(
    EAliasShell Id, string Title, EAliasSyntax Syntax, IReadOnlyList<string> Files, IReadOnlyList<string> ReadFiles, bool IsUsed)
{
    /// <summary>The ones to write to. Empty for cmd and for a PowerShell that runs no profile: they get command files.</summary>
    public IReadOnlyList<string> WriteFiles { get; init; } = Files;

    public string? CommandDir { get; init; }
    public string? Note { get; init; }

    /// <summary>Why it cannot be set here.</summary>
    public string? Problem { get; init; }

    public IEnumerable<AliasTarget> Targets(string name, bool withCopy)
    {
        IReadOnlyList<(string Name, string Program)> aliases = AliasName.All(name, withCopy);
        return CommandDir == null
            ? WriteFiles.Select(file => new AliasTarget(file, Syntax, aliases))
            : aliases.Select(alias => new AliasTarget(Path.Combine(CommandDir, alias.Name + ".cmd"), EAliasSyntax.Cmd, [alias]));
    }

    public static IReadOnlyList<ShellSetup> Of(ShellEnvironment pc)
    {
        List<ShellSetup> shells = [];
        if (pc.ZshDir != null)
        {
            // .zshrc is read by every zsh somebody types into, login shell (Terminal on a Mac) or not.
            string rc = Path.Combine(pc.ZshDir, ".zshrc");
            shells.Add(new ShellSetup(EAliasShell.Zsh, "zsh", EAliasSyntax.Sh, [rc],
                [rc, Path.Combine(pc.ZshDir, ".zshenv"), Path.Combine(pc.ZshDir, ".zprofile"), Path.Combine(pc.ZshDir, ".zlogin"), Path.Combine(pc.Home, ".zshenv")],
                pc.LoginShell == "zsh" || File.Exists(rc)));
        }

        if (pc.HasBash)
        {
            shells.Add(Bash(pc));
        }

        if (pc.FishDir != null)
        {
            // A file of its own, which fish reads as well as config.fish.
            string confDir = Path.Combine(pc.FishDir, "conf.d");
            string own = Path.Combine(confDir, "dcx-ops.fish");
            IEnumerable<string> others = Directory.Exists(confDir) ? Directory.GetFiles(confDir, "*.fish") : [];
            shells.Add(new ShellSetup(EAliasShell.Fish, "fish", EAliasSyntax.Fish, [own], [Path.Combine(pc.FishDir, "config.fish"), ..others],
                pc.LoginShell == "fish" || Directory.Exists(pc.FishDir)));
        }

        if (pc.WindowsPowerShell != null)
        {
            shells.Add(PowerShell(pc, EAliasShell.WindowsPowerShell, "Windows PowerShell 5", pc.WindowsPowerShell));
        }

        if (pc.PowerShell != null)
        {
            shells.Add(PowerShell(pc, EAliasShell.PowerShell, "PowerShell 7", pc.PowerShell));
        }

        if (pc.CommandDir != null)
        {
            shells.Add(new ShellSetup(EAliasShell.Cmd, "cmd.exe", EAliasSyntax.Cmd, [], [], true) { CommandDir = pc.CommandDir, Problem = CommandDirProblem(pc) });
        }

        return shells;
    }

    private static ShellSetup Bash(ShellEnvironment pc)
    {
        string rc = Path.Combine(pc.Home, ".bashrc");
        string[] loginFiles = [Path.Combine(pc.Home, ".bash_profile"), Path.Combine(pc.Home, ".bash_login"), Path.Combine(pc.Home, ".profile")];
        // A login shell (Terminal on a Mac, Git Bash, ssh) reads the first of these and not .bashrc, unless that file does it.
        string? login = loginFiles.FirstOrDefault(File.Exists);
        bool loginReadsRc = login != null && Regex.IsMatch(File.ReadAllText(login), @"^[^#\r\n]*\.bashrc\b", RegexOptions.Multiline);
        return new ShellSetup(EAliasShell.Bash, pc.IsWindows ? "Git Bash" : "bash", EAliasSyntax.Sh, [rc, ..loginFiles],
            [rc, ..loginFiles, Path.Combine(pc.Home, ".bash_aliases")], pc.IsWindows || pc.LoginShell == "bash" || login != null || File.Exists(rc))
        {
            WriteFiles = loginReadsRc ? [rc] : [rc, login ?? loginFiles[0]],
        };
    }

    private static ShellSetup PowerShell(ShellEnvironment pc, EAliasShell id, string title, PowerShellProfile profile)
    {
        var shell = new ShellSetup(id, title, EAliasSyntax.PowerShell, [profile.File], [profile.File, profile.HostFile],
            pc.IsWindows || pc.LoginShell == "pwsh" || File.Exists(profile.File) || File.Exists(profile.HostFile));
        if (profile.Runs)
        {
            return shell;
        }

        string note = $"Its execution policy ({profile.Policy}) does not let profiles run, so it gets the command file for cmd.exe instead.";
        return shell with { WriteFiles = [], CommandDir = pc.CommandDir, Note = note, Problem = pc.CommandDir == null ? note : CommandDirProblem(pc) };
    }

    private static string? CommandDirProblem(ShellEnvironment pc) => pc.PathDirs.Any(dir =>
        string.Equals(dir.TrimEnd('\\', '/'), pc.CommandDir, StringComparison.OrdinalIgnoreCase))
        ? null
        : $"{pc.CommandDir} is not on the PATH, so a command file there would not be found. Windows normally has it there; add it to your PATH and restart DCX Ops.";
}
