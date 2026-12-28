using System.Text;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Logs;

/// <summary>The commands that follow a log. Remote ones are bash text for <see cref="ISshCommandBuilder"/>.</summary>
public static class LogCommands
{
    /// <summary>So much of a container's log is looked through for what was missed while the connection was gone.</summary>
    private const int MaxMissedLines = 20_000;

    /// <summary>
    /// Ending ssh here does not end the command there, and a follower of a quiet log would stay for good, because it only notices when it writes. So
    /// it says something every 15 seconds, which <see cref="RemoteLineFilter"/> takes out again, and ends when nobody is there to take it.
    /// </summary>
    private const string Beat = "(trap '' PIPE; while sleep 15 >/dev/null 2>&1; do printf '\\036h\\n' 2>/dev/null || { kill $$; exit; }; done) </dev/null 2>/dev/null & b=$!; ";

    /// <summary>With the time in front of each line, which the page hides: only that says where a line is in the log.</summary>
    public static ProcessSpec LocalDocker(string container, int lines) => new("docker", "logs", "-f", "-t", "--tail", lines.ToString(), container);

    /// <summary>What was written after a time, then what comes.</summary>
    public static ProcessSpec LocalDockerSince(string container, string since, bool isFirst) =>
        new("docker", "logs", "-f", "-t", "--tail", isFirst ? "0" : MaxMissedLines.ToString(), "--since", since, container);

    /// <summary>The path with today's date and "~" filled in. It may still hold globs.</summary>
    public static string LocalPattern(string path, ConfigPaths paths, DateTime now) =>
        paths.Resolve(LogPath.Fill(path, now));

    /// <param name="container">Of the source, or of its service there.</param>
    public static string RemoteDocker(string container, int lines) => FollowDocker($"--tail {lines} {Shell.Quote(container)}");

    /// <param name="since">Null at the first time: from now on, by the clock of the host, which it says in a line "s time" behind the sign 30.</param>
    public static string RemoteDockerSince(string container, string? since) => since == null
        ? $"now=$(date -u +%Y-%m-%dT%H:%M:%SZ); printf '\\036s %s\\n' \"$now\"; {FollowDocker($"--tail 0 --since \"$now\" {Shell.Quote(container)}")}"
        : FollowDocker($"--tail {MaxMissedLines} --since {Shell.Quote(since)} {Shell.Quote(container)}");

    private static string FollowDocker(string args) => Beat
        + $"trap 'kill $d $b 2>/dev/null' EXIT; trap 'exit' TERM HUP INT; docker logs -f -t {args} 2>&1 & d=$!; wait $d; exit $?";

    /// <summary>
    /// What <see cref="FileFollower"/> does, on another host: looks every second how large the files are, and sends what is new. Each piece comes
    /// behind a line that says where it is from, so that a connection that broke can go on exactly there. Read by <see cref="RemoteFileReader"/>.
    /// </summary>
    /// <param name="lines">Of each file at the start; with <paramref name="resume"/> it goes on there, and other files are new from their first line.</param>
    public static string RemoteFiles(string path, bool newestOnly, int lines, IReadOnlyList<FilePosition>? resume = null)
    {
        // For the bash of any system, also version 3 of macOS, which has no maps.
        string positions = string.Concat((resume ?? []).Select((file, k) => $"f[{k}]={Shell.Quote(file.Path)}; o[{k}]={file.Offset}; i[{k}]={Shell.Quote(file.Mark)}; "));
        return StatFunction + positions + $"n={resume?.Count ?? 0}; behind={(resume == null ? 0 : FileFollower.MaxBehind)}; " + $$"""
            first=1; t=0; waits=
            while :; do
              more=
              list=$(st {{QuotePattern(path)}} 2>/dev/null)
              {{(newestOnly ? "[ -z \"$list\" ] || list=$(printf '%s\\n' \"$list\" | sort -k3,3n | tail -n 1)" : "")}}
              if [ -z "$list" ] && [ -z "$waits" ]; then printf '\036w\n'; waits=1; fi
              set -f; IFS=$'\n'; rows=($list); unset IFS; set +f
              for row in "${rows[@]}"; do
                ino=${row%% *}; row=${row#* }; size=${row%% *}; row=${row#* }; time=${row%% *}; name=${row#* }
                k=-1; for ((j = 0; j < n; j++)); do if [ "${f[j]}" = "$name" ]; then k=$j; break; fi; done
                if [ $k = -1 ]; then
                  k=$n; n=$((n + 1)); f[k]=$name; i[k]=$ino; o[k]=0
                  if [ -n "$first" ] && [ $behind = 0 ]; then
                    for try in 1 2 3; do b=$(tail -n {{lines}} "$name" | wc -c); now=$(st "$name"); now=${now#* }; now=${now%% *}; [ "$now" = "$size" ] && break; size=$now; done
                    o[k]=$((size - b)); [ ${o[k]} -ge 0 ] || o[k]=0
                  fi
                  printf '\036p %s 0 %s %s\n' "${o[k]}" "$ino" "$name"
                elif [ "${i[k]}" != "$ino" ] || [ "$size" -lt "${o[k]}" ]; then
                  i[k]=$ino; o[k]=0
                fi
                if [ -n "$first" ] && [ $behind -gt 0 ] && [ $((size - o[k])) -gt $behind ]; then o[k]=$((size - behind)); fi
                c=$((size - o[k])); if [ $c -gt 1048576 ]; then c=1048576; more=1; fi
                if [ $c -gt 0 ]; then
                  printf '\036f %s %s %s %s\n' "${o[k]}" "$c" "$ino" "$name"
                  tail -c +$((o[k] + 1)) "$name" | head -c $c
                  o[k]=$((o[k] + c))
                fi
              done
              first=
              [ -n "$more" ] && continue
              t=$((t + 1)); [ $((t % 15)) != 0 ] || printf '\036h\n' || exit
              sleep 1
            done
            """.ReplaceLineEndings("\n");
    }

    /// <summary>"inode size time name" of each file; GNU and busybox are asked in another way than macOS and BSD.</summary>
    private const string StatFunction = "if stat -c %s / >/dev/null 2>&1; then st() { stat -L -c '%i %s %Y %n' \"$@\"; }; else st() { stat -L -f '%i %z %m %N' \"$@\"; }; fi; ";

    /// <summary>
    /// Lines of a file on another host that come before a place in it. When that is its beginning, the last ones of the file that was written
    /// before it. Answers with a line "o end path" behind the sign 30, then the text up to there; nothing when there is nothing before.
    /// </summary>
    /// <param name="file">Null: the newest file.</param>
    /// <param name="all">The files it can go back to, as a path with wildcards; null: only this file.</param>
    public static string RemoteOlder(string? file, long before, string? all, int lines, int maxBytes)
    {
        string sorted = $"st {(all == null ? "/dev/null/none" : QuotePattern(all))} 2>/dev/null | sort -k3,3n | cut -d' ' -f4-";
        string choose = file == null ? $"f=$({sorted} | tail -n 1); " : before > 0 ? $"f={Shell.Quote(file)}; e={before}; "
            : $"f=; for p in $(IFS=; {sorted} | tr ' ' '\\001'); do p=$(printf '%s' \"$p\" | tr '\\001' ' '); [ \"$p\" = {Shell.Quote(file)} ] && break; f=$p; done; ";
        return StatFunction + choose
            + "[ -n \"$f\" ] && [ -f \"$f\" ] || exit 0; [ -n \"$e\" ] || { e=$(st \"$f\"); e=${e#* }; e=${e%% *}; }; "
            + $"b=$e; [ $b -le {maxBytes} ] || b={maxBytes}; printf '\\036o %s %s\\n' \"$e\" \"$f\"; tail -c +$((e - b + 1)) \"$f\" | head -c $b | tail -n {lines}";
    }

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
