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
        paths.Resolve(LogPath.Fill(path, now));

    /// <param name="container">Of the source, or of its service there.</param>
    public static string Remote(LogSourceConfig source, string? container, ConfigPaths paths, int lines) => EndWithSession + (source.Type == ELogSourceType.Docker
        ? $"exec docker logs -f --tail {lines} {Shell.Quote(container!)}"
        : source.NewestOnly ? RemoteNewest(paths.Resolve(source.Path!), lines) : RemoteFile(paths.Resolve(source.Path!), lines));

    private static string RemoteFile(string path, int lines)
    {
        string pattern = QuotePattern(path);
        return $"until ls -d {pattern} >/dev/null 2>&1; do echo {Shell.Quote($"waiting for {path}")}; sleep 5; done; exec tail -n {lines} -F {pattern}";
    }

    /// <summary>Looks again every few seconds, so it goes on with the next day's file. A file that comes later is shown from its first line.</summary>
    private static string RemoteNewest(string path, int lines) =>
        $"f=; t=; from={lines}; trap '[ -z \"$t\" ] || kill $t 2>/dev/null; exit' TERM HUP INT; echo {Shell.Quote($"waiting for {path}")}; "
        + $"while :; do n=$(ls -td {QuotePattern(path)} 2>/dev/null | head -n 1); "
        + "if [ -n \"$n\" ] && [ \"$n\" != \"$f\" ]; then [ -z \"$t\" ] || kill $t 2>/dev/null; echo \"==> $n <==\"; tail -n \"$from\" -F \"$n\" & t=$!; f=$n; from=+1; fi; "
        + "sleep 5 & wait $!; done";

    /// <summary>What a remote source has right now: "@file" lines with the matching files, the newest last, then its last lines.</summary>
    public static string RemoteLook(LogSourceConfig source, string? container, ConfigPaths paths, int lines)
    {
        if (source.Type == ELogSourceType.Docker)
        {
            return $"docker logs --tail {lines} {Shell.Quote(container!)} 2>&1";
        }

        string pattern = QuotePattern(paths.Resolve(source.Path!));
        return $"files=$(ls -trd {pattern} 2>/dev/null); [ -n \"$files\" ] || exit 0; printf '%s\\n' \"$files\" | sed 's/^/@file /'; tail -n {lines} \"$(printf '%s\\n' \"$files\" | tail -n 1)\"";
    }

    /// <summary>
    /// Everything is literal except * and ?, a leading "~/", and a date (<see cref="LogPath"/>), which is the host's date (its log files are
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
            else if (path[i] == '%' && LogPath.DateToken().Match(path, i) is { Success: true } token && token.Index == i)
            {
                Flush();
                result.Append($"$(date {LogPath.ToDateProgram(token)})");
                i += token.Length - 1;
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
