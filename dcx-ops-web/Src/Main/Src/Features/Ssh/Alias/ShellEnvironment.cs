using Main.Core.Processes;

namespace Main.Features.Ssh.Alias;

/// <summary>What the shells of this PC are and where they look for their startup files. A property that is null: no such shell.</summary>
/// <param name="LoginShell">Program name, e.g. "zsh"; null on Windows.</param>
/// <param name="PathDirs">The PATH.</param>
public sealed record ShellEnvironment(bool IsWindows, string Home, string? LoginShell, IReadOnlyList<string> PathDirs)
{
    /// <summary>ZDOTDIR, normally the home folder.</summary>
    public string? ZshDir { get; init; }

    public bool HasBash { get; init; }

    /// <summary>~/.config/fish</summary>
    public string? FishDir { get; init; }

    /// <summary>PowerShell 7.</summary>
    public PowerShellProfile? PowerShell { get; init; }

    /// <summary>PowerShell 5.</summary>
    public PowerShellProfile? WindowsPowerShell { get; init; }

    /// <summary>
    /// For cmd.exe, which has no startup file: a folder of the user that Windows itself puts on the PATH.
    /// </summary>
    public string? CommandDir { get; init; }
}

/// <param name="File">CurrentUserAllHosts, which the VS Code terminal and ISE read too.</param>
/// <param name="HostFile">CurrentUserCurrentHost, what $PROFILE means.</param>
/// <param name="Policy">The execution policy in effect.</param>
public sealed record PowerShellProfile(string File, string HostFile, string Policy)
{
    /// <summary>With another policy an own, unsigned profile does not run; PowerShell then shows an error at every start.</summary>
    public bool Runs => Policy is "RemoteSigned" or "Unrestricted" or "Bypass";
}

public interface IShellEnvironmentReader
{
    Task<ShellEnvironment> ReadAsync();
}

public sealed class ShellEnvironmentReader(IProcessRunner runner, IToolResolver tools) : IShellEnvironmentReader
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<ShellEnvironment> ReadAsync()
    {
        bool windows = OperatingSystem.IsWindows();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? loginShell = windows ? null : Path.GetFileName(Environment.GetEnvironmentVariable("SHELL"));
        string[] path = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Task<string?> zshDir = windows ? Task.FromResult<string?>(null) : FindZshDirAsync(home);
        Task<PowerShellProfile?> powerShell = FindProfileAsync("pwsh");
        Task<PowerShellProfile?> windowsPowerShell = windows ? FindProfileAsync("powershell") : Task.FromResult<PowerShellProfile?>(null);

        string configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } set ? set : Path.Combine(home, ".config");
        return new ShellEnvironment(windows, home, loginShell, path)
        {
            ZshDir = await zshDir,
            HasBash = tools.Find("bash") != null,
            FishDir = !windows && tools.Find("fish") != null ? Path.Combine(configHome, "fish") : null,
            PowerShell = await powerShell,
            WindowsPowerShell = await windowsPowerShell,
            CommandDir = windows ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps") : null,
        };
    }

    /// <summary>ZDOTDIR is often set in ~/.zshenv, where only zsh itself sees it.</summary>
    private async Task<string?> FindZshDirAsync(string home)
    {
        if (tools.Find("zsh") is not { } zsh)
        {
            return null;
        }

        IReadOnlyList<string> answer = await AskAsync(new ProcessSpec(zsh, "-c", "print -r -- \"dcx:${ZDOTDIR:-$HOME}\""));
        return answer.Count == 1 && Path.IsPathFullyQualified(answer[0]) ? answer[0] : home;
    }

    /// <summary>Only PowerShell knows: the Documents folder may be moved (OneDrive), and the policy comes from several places.</summary>
    private async Task<PowerShellProfile?> FindProfileAsync(string program)
    {
        if (tools.Find(program) is not { } path)
        {
            return null;
        }

        const string question = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; 'dcx:' + $PROFILE.CurrentUserAllHosts; 'dcx:' + $PROFILE.CurrentUserCurrentHost; 'dcx:' + (Get-ExecutionPolicy)";
        IReadOnlyList<string> answer = await AskAsync(new ProcessSpec(path, "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", question));
        return answer.Count == 3 && Path.IsPathFullyQualified(answer[0]) ? new PowerShellProfile(answer[0], answer[1], answer[2]) : null;
    }

    private async Task<IReadOnlyList<string>> AskAsync(ProcessSpec spec)
    {
        const string mark = "dcx:";
        CapturedResult result = await runner.CaptureAsync(spec, Timeout);
        return result.StdOut.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith(mark)).Select(line => line[mark.Length..]).ToList();
    }
}
