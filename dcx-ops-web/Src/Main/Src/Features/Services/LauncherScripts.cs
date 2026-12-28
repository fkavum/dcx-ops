using System.Text;
using System.Text.RegularExpressions;
using Main.Core.Config;

namespace Main.Features.Services;

/// <summary>What a launcher wrote for one service.</summary>
public sealed record LauncherScript(int Number, string Service, string FilePath);

/// <summary>
/// Reads what a launcher writes, by the contract in <see cref="LauncherConfig"/> (dcx-ops-manager/docs/project-model.md explains it). A script of
/// it normally ends in a terminal window; here it becomes the script of a job.
/// </summary>
public static partial class LauncherScripts
{
    /// <summary>Whether this script is one, as far as its folder tells.</summary>
    public static bool IsLauncher(ModeStartConfig start, string scriptPath)
    {
        if (start.Kind != EModeStartKind.Launcher || start.Launcher is not { } launcher)
        {
            return false;
        }

        string dir = Path.GetDirectoryName(scriptPath)!;
        return launcher.MarkerFiles.Count == 0 || launcher.MarkerFiles.Any(name => File.Exists(Path.Combine(dir, name)));
    }

    public static string FolderOf(LauncherConfig launcher, string scriptPath) => Path.GetFullPath(launcher.OutputFolder, Path.GetDirectoryName(scriptPath)!);

    /// <summary>What is there now, in order. Removing older ones is the launcher's work.</summary>
    public static List<LauncherScript> Read(LauncherConfig launcher, string scriptPath)
    {
        string dir = FolderOf(launcher, scriptPath);
        if (!Directory.Exists(dir))
        {
            return [];
        }

        string pattern = Regex.Escape(launcher.Files).Replace(Regex.Escape(LauncherConfig.NumberToken), @"(?<number>\d+)").Replace(Regex.Escape(LauncherConfig.ServiceToken), "(?<service>.+)");
        return Directory.GetFiles(dir, "*" + Path.GetExtension(scriptPath))
            .Select(file => (File: file, Match: Regex.Match(Path.GetFileNameWithoutExtension(file), $"^{pattern}$")))
            .Where(item => item.Match.Success)
            .Select(item => new LauncherScript(int.TryParse(item.Match.Groups["number"].Value, out int number) ? number : 0, item.Match.Groups["service"].Value, item.File))
            .OrderBy(script => script.Number).ThenBy(script => script.Service, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The script for a job:
    /// - nothing from the end line on: it is for the window, like a shell that stays open. The job ends when the service does, with its exit code;
    /// - without the lines to drop, such as signal handlers for the window. One that ends its whole process group would end the app as well;
    /// - a "docker compose up" as the last command becomes "up -d" and "logs -f". Containers then belong to Docker, not to the job: closing
    ///   the app does not take them down.
    /// </summary>
    public static string ToJobScript(LauncherConfig launcher, string text, bool windows)
    {
        List<string> lines = text.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        string? endLine = windows ? launcher.WindowsEndLine : launcher.EndLine;
        int end = string.IsNullOrEmpty(endLine) ? lines.Count : lines.IndexOf(endLine);
        List<string> body = lines.Take(Math.Max(end, 0)).Where(line => line.Length > 0 && !launcher.DropLines.Any(start => start.Length > 0 && line.StartsWith(start, StringComparison.Ordinal))).ToList();
        if (body.Count == 0)
        {
            throw new InvalidOperationException(end < 0
                ? $"The launcher wrote a script without the line \"{endLine}\" ({(windows ? "windowsEndLine" : "endLine")} of the launcher in the project's settings)."
                : "The launcher wrote an empty script.");
        }

        body[^1] = Detach(body[^1]);
        string newLine = windows ? "\r\n" : "\n";
        return string.Join(newLine, body) + newLine;
    }

    /// <summary>The line that runs the service, for showing it.</summary>
    public static string MainCommand(string jobScript) => jobScript.TrimEnd().Split('\n')[^1];

    private static string Detach(string command)
    {
        Match match = ComposeUp().Match(command);
        return match.Success
            ? $"{match.Groups["compose"].Value} up{match.Groups["options"].Value} -d && {match.Groups["compose"].Value} logs -f --tail 200"
            : command;
    }

    public static void Write(string path, string script) => File.WriteAllText(path, script, new UTF8Encoding(false));

    [GeneratedRegex(@"^(?<compose>.*\bdocker compose\b.*?)\s+up(?<options>(?:\s+--build)?)\s*$")]
    private static partial Regex ComposeUp();
}
