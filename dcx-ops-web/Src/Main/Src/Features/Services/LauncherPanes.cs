using System.Text;
using System.Text.RegularExpressions;

namespace Main.Features.Services;

/// <summary>One service of a launcher run: a script that waits for what the service needs and then runs it.</summary>
public sealed record LauncherPane(int Number, string Name, string FilePath);

/// <summary>
/// The shared project launcher (run-docker / run-manual with project.sh next to them) writes one script per service to
/// .run/ and opens a terminal window for each. The app lets it do everything but the windows, and runs those scripts as
/// jobs. This class is the only place that knows what they look like.
/// </summary>
public static partial class LauncherPanes
{
    /// <summary>The pane that brings up what several projects share (the common database).</summary>
    public const string Infra = "infra";

    /// <summary>Other run scripts, without project.sh or project.cmd, are run as they are.</summary>
    public static bool IsLauncher(string scriptPath)
    {
        string dir = Path.GetDirectoryName(scriptPath)!;
        return File.Exists(Path.Combine(dir, "project.sh")) || File.Exists(Path.Combine(dir, "project.cmd"));
    }

    /// <summary>What the launcher wrote for "docker" or "manual"; it deletes older ones itself.</summary>
    public static List<LauncherPane> Read(string scriptPath, string mode)
    {
        string dir = Path.Combine(Path.GetDirectoryName(scriptPath)!, ".run");
        string extension = Path.GetExtension(scriptPath);
        if (!Directory.Exists(dir))
        {
            return [];
        }

        return Directory.GetFiles(dir, $"{mode}-*{extension}")
            .Select(file => (File: file, Match: FileName().Match(Path.GetFileNameWithoutExtension(file))))
            .Where(item => item.Match.Success)
            .Select(item => new LauncherPane(int.Parse(item.Match.Groups[1].Value), item.Match.Groups[2].Value, item.File))
            .OrderBy(pane => pane.Number)
            .ToList();
    }

    /// <summary>
    /// The pane script without its terminal parts:
    /// - no interactive shell at the end, so the job ends when the service does, with its exit code;
    /// - no traps: theirs is "kill 0", which signals the whole process group, and the app is in the same group;
    /// - "docker compose up" becomes "up -d" plus "logs -f". Containers then belong to Docker, not to the job: closing the
    ///   app does not take them down (least of all the shared database), and stopping them is stop.sh's work.
    /// </summary>
    public static string ToJobScript(string text, bool windows)
    {
        List<string> lines = text.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        int end = windows ? lines.IndexOf("echo.") : lines.IndexOf("__st=$?");
        if (end < 0)
        {
            throw new InvalidOperationException(
                "The launcher's pane script does not look as expected (LauncherPanes.cs reads it). Start the project in your own terminal instead.");
        }

        List<string> body = lines.Take(end).Where(line => !line.StartsWith("trap ") && line.Length > 0).ToList();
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

    [GeneratedRegex(@"^(?:docker|manual)-(\d+)-(.+)$")]
    private static partial Regex FileName();

    [GeneratedRegex(@"^(?<compose>.*\bdocker compose\b.*?)\s+up(?<options>(?:\s+--build)?)\s*$")]
    private static partial Regex ComposeUp();
}
