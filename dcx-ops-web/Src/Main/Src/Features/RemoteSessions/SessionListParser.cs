using System.Text.Json;
using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Streams;

namespace Main.Features.RemoteSessions;

/// <summary>What the app writes next to a run, to know it again.</summary>
/// <param name="Project">Null for a script of the General tab.</param>
public sealed record SessionLabel(string? Project, string Script, string Title, string CommandLine, DateTime StartedAt);

/// <summary>A run the app started in a screen session, on this or another PC of the user.</summary>
public sealed record RemoteSession(string Name, SessionLabel Label, ERunState State, int? ExitCode, long LogBytes, string AttachCommand)
{
    /// <summary>Whether a message is sent when it ends; from <see cref="RunNotices"/>, not from the host.</summary>
    public ENotifyEnd Notify { get; init; }
}

/// <summary>A screen session somebody started by hand.</summary>
public sealed record OtherSession(string Name, bool Attached, string AttachCommand);

public sealed record SessionList(IReadOnlyList<RemoteSession> Sessions, IReadOnlyList<OtherSession> Others, bool ScreenInstalled);

/// <summary>Reads what <see cref="SessionScripts.List"/> prints.</summary>
public static partial class SessionListParser
{
    // "	12345.name	(Detached)", on Linux with the date in between; also "(Multi, attached)", "(Dead ???)".
    [GeneratedRegex(@"^\s+(\d+\.(\S+))\s.*\(([^()]+)\)\s*$")]
    private static partial Regex ScreenPattern();

    /// <param name="attachCommand">Session to the command a person types to open it.</param>
    public static SessionList Parse(string output, Func<string, string> attachCommand)
    {
        List<(string Id, string Name, string State)> screens = [];
        List<Dictionary<string, string>> runs = [];
        bool screenInstalled = true;
        bool started = false;
        foreach (string line in output.Split('\n').Select(line => line.TrimEnd('\r')))
        {
            // Whatever a login prints comes before this.
            started |= line == "@list";
            int space = line.IndexOf(' ');
            string key = space < 0 ? line : line[..space];
            string value = space < 0 ? "" : line[(space + 1)..];
            if (!started)
            {
                continue;
            }

            switch (key)
            {
                case "@no-screen":
                    screenInstalled = false;
                    break;
                case "@screen" when ScreenPattern().Match(value) is { Success: true } match:
                    screens.Add((match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value));
                    break;
                case "@run":
                    runs.Add(new Dictionary<string, string> { [key] = value });
                    break;
                case "@info" or "@size" or "@stopped" or "@exit" when runs.Count > 0:
                    runs[^1][key] = value;
                    break;
            }
        }

        // A dead entry is a leftover file of screen, not a session.
        screens.RemoveAll(screen => screen.State.StartsWith("Dead", StringComparison.OrdinalIgnoreCase));
        HashSet<string> alive = screens.Select(screen => screen.Name).ToHashSet();
        List<RemoteSession> sessions = runs
            .Select(run => ToSession(run, alive, attachCommand))
            .OfType<RemoteSession>()
            .OrderByDescending(session => session.Label.StartedAt)
            .ToList();

        HashSet<string> own = sessions.Select(session => session.Name).ToHashSet();
        List<OtherSession> others = screens
            .Where(screen => !own.Contains(screen.Name))
            .Select(screen => new OtherSession(screen.Name, screen.State.Contains("attached", StringComparison.OrdinalIgnoreCase)
                && !screen.State.StartsWith("Detached", StringComparison.OrdinalIgnoreCase), attachCommand(screen.Id)))
            .ToList();
        return new SessionList(sessions, others, screenInstalled);
    }

    private static RemoteSession? ToSession(Dictionary<string, string> run, HashSet<string> alive, Func<string, string> attachCommand)
    {
        string name = run["@run"];
        SessionLabel? label;
        try
        {
            label = JsonSerializer.Deserialize<SessionLabel>(run.GetValueOrDefault("@info", ""), AppJson.Options);
        }
        catch (JsonException)
        {
            return null; // not written by this app
        }

        if (label == null || !SessionScripts.SessionNamePattern().IsMatch(name))
        {
            return null;
        }

        int? exitCode = int.TryParse(run.GetValueOrDefault("@exit"), out int code) ? code : null;
        ERunState state = exitCode switch
        {
            0 => ERunState.Succeeded,
            not null => ERunState.Failed,
            null when run.ContainsKey("@stopped") => ERunState.Cancelled,
            null => alive.Contains(name) ? ERunState.Running : ERunState.Interrupted,
        };
        _ = long.TryParse(run.GetValueOrDefault("@size"), out long bytes);
        return new RemoteSession(name, label, state, exitCode, bytes, attachCommand(name));
    }
}
