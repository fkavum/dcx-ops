using System.Text;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Logs;

/// <summary>The commands that follow a log. Remote ones are bash text for <see cref="ISshCommandBuilder"/>.</summary>
public static class LogCommands
{
    /// <summary>
    /// Ending ssh here does not end the command there, and a follower of a quiet log would stay for good. This one notices that
    /// its parent (the ssh session) is gone. $$ and $PPID keep the values of the main shell, whose place the follower takes.
    /// </summary>
    private const string EndWithSession =
        "(while sleep 5; do p=$(ps -o ppid= -p $$); [ \"${p// /}\" = \"$PPID\" ] || { kill $$; exit; }; done) </dev/null >/dev/null 2>&1 & ";

    public static ProcessSpec LocalDocker(string container, int lines) =>
        new("docker", "logs", "-f", "--tail", lines.ToString(), container);

    /// <summary>The path with today's date and "~" filled in. It may still hold globs.</summary>
    public static string LocalPattern(string path, ConfigPaths paths, DateTime now) =>
        paths.Resolve(path.Replace("%DATE%", now.ToString("yyyyMMdd")));

    public static string Remote(LogSourceConfig source, ConfigPaths paths, int lines) => EndWithSession + (source.Type == ELogSourceType.Docker
        ? $"exec docker logs -f --tail {lines} {Shell.Quote(source.Container!)}"
        : RemoteFile(paths.Resolve(source.Path!), lines));

    private static string RemoteFile(string path, int lines)
    {
        string pattern = QuotePattern(path);
        return $"until ls -d {pattern} >/dev/null 2>&1; do echo {Shell.Quote($"waiting for {path}")}; sleep 5; done; exec tail -n {lines} -F {pattern}";
    }

    /// <summary>
    /// Everything is literal except * and ?, a leading "~/", and %DATE%, which is the host's date (its log files are
    /// named after its clock, not after ours).
    /// </summary>
    public static string QuotePattern(string path)
    {
        var result = new StringBuilder();
        if (path.StartsWith("~/"))
        {
            result.Append("~/");
            path = path[2..];
        }

        var literal = new StringBuilder();
        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] is '*' or '?')
            {
                Flush();
                result.Append(path[i]);
            }
            else if (string.CompareOrdinal(path, i, "%DATE%", 0, 6) == 0)
            {
                Flush();
                result.Append("$(date +%Y%m%d)");
                i += 5;
            }
            else
            {
                literal.Append(path[i]);
            }
        }

        Flush();
        return result.ToString();

        void Flush()
        {
            if (literal.Length > 0)
            {
                result.Append(Shell.Quote(literal.ToString()));
                literal.Clear();
            }
        }
    }
}
