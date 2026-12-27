using System.Text.RegularExpressions;
using Main.Features.Scripts;
using Main.Features.Ssh.Contracts;

namespace Main.Features.RemoteSessions;

/// <summary>
/// The bash programs that run on a host. They are sent through the input of "bash -s", so no text passes a second shell and
/// nothing shows up in the host's process list. Everything about a run is in one folder on the host, ~/.dcx-ops/runs/&lt;session&gt;:
/// info (JSON), run.sh, screenrc, output.log, pid, and at the end "exit" (the exit code) or "stopped".
/// The host is the only place that knows; the app stores nothing, so it finds its runs again after a restart.
/// </summary>
public static partial class SessionScripts
{
    /// <summary>Also keeps a name from leaving the runs folder, or from meaning something to screen.</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,79}$")]
    public static partial Regex SessionNamePattern();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex EnvNamePattern();

    // The old screen of macOS (4.00.03) cannot name the log file on the command line, but every version reads it from a screenrc.
    // The log holds what the session's terminal shows, so a password prompt is visible in it.
    // "$SHELL -lic": the same PATH as in a terminal the user opens; ssh alone gives a much shorter one.
    private const string StartTemplate = """
        umask 077
        run="$HOME/.dcx-ops/runs/"__NAME__
        fail() { echo "$1" >&2; rm -rf -- "$run"; exit 1; }
        command -v screen >/dev/null || { echo "screen is not installed on this host." >&2; exit 1; }
        mkdir -p "$HOME/.dcx-ops/runs" || exit 1
        mkdir "$run" || exit 1
        printf '%s\n' __INFO__ > "$run/info"
        printf '%s' __ENV__ > "$run/env"
        printf '%s' __RUN__ > "$run/run.sh"
        : > "$run/output.log"
        printf '%s\n' 'startup_message off' "logfile \"$run/output.log\"" 'logfile flush 1' 'deflog on' 'defscrollback 10000' > "$run/screenrc"
        export DCX_OPS_RUN="$run"
        screen -c "$run/screenrc" -dmS __NAME__ "${SHELL:-/bin/bash}" -lic 'exec bash "$DCX_OPS_RUN/run.sh"' < /dev/null > "$run/start.log" 2>&1 \
          || fail "screen could not start the session: $(cat "$run/start.log")"
        for _ in $(seq 1 60); do
          [ -s "$run/pid" ] && break
          sleep 0.25
        done
        [ -s "$run/pid" ] || { cat "$run/output.log" >&2; screen -S __NAME__ -X quit > /dev/null; fail "The script did not start within 15 seconds."; }
        echo "Started screen session "__NAME__
        """;

    private const string RunTemplate = """
        run="$DCX_OPS_RUN"
        unset DCX_OPS_RUN
        echo $$ > "$run/pid"
        finish() {
          printf '\n[exit code %s]\n' "$1"
          echo "$1" > "$run/exit.new" && mv "$run/exit.new" "$run/exit"
          exit "$1"
        }
        . "$run/env"
        rm -f "$run/env"
        cd __DIR__ || finish 1
        printf '$ %s\n\n' __DISPLAY__
        __COMMAND__
        finish $?

        """;

    private const string ListTemplate = """
        echo "@list"
        command -v screen > /dev/null || { echo "@no-screen"; exit 0; }
        screen -ls | sed 's/^/@screen /'
        for run in "$HOME/.dcx-ops/runs"/*/; do
          run="${run%/}"
          [ -f "$run/info" ] || continue
          echo "@run ${run##*/}"
          echo "@info $(cat "$run/info")"
          echo "@size $(wc -c < "$run/output.log" | tr -d ' ')"
          [ -f "$run/stopped" ] && echo "@stopped"
          [ -f "$run/exit" ] && echo "@exit $(cat "$run/exit")"
        done
        exit 0
        """;

    // Copies the log piece by piece instead of using "tail -f": that would have to be killed at the end, possibly before it
    // has sent everything, and it stays behind on the host when the connection breaks.
    private const string FollowTemplate = """
        run="$HOME/.dcx-ops/runs/"__NAME__
        log="$run/output.log"
        [ -f "$log" ] || { echo "This run is no longer on the host."; exit 1; }
        parents() { ps -o ppid= -p $$; ps -o ppid= -p $PPID; }
        connection="$(parents)"
        max=__MAX__
        offset=0
        size=$(($(wc -c < "$log")))
        if [ "$max" -gt 0 ] && [ "$size" -gt "$max" ]; then
          offset=$((size - max))
          echo "[$offset bytes of earlier output not shown]"
        fi
        while :; do
          ended=
          if [ -f "$run/exit" ] || [ -f "$run/stopped" ] || ! screen -ls | grep -q "[.]"__NAME__"[[:space:]]"; then
            ended=1
            sleep 1
          fi
          size=$(($(wc -c < "$log")))
          if [ "$size" -gt "$offset" ]; then
            tail -c "+$((offset + 1))" "$log" | head -c "$((size - offset))" || exit 1
            offset=$size
          fi
          [ -z "$ended" ] || break
          [ "$(parents)" = "$connection" ] || exit 1
          sleep 1
        done
        if [ -f "$run/exit" ]; then exit "$(cat "$run/exit")"; fi
        if [ -f "$run/stopped" ]; then echo; echo "[stopped]"; exit 1; fi
        echo; echo "[ended without an exit code: killed, or the host was restarted]"
        exit 1
        """;

    // Closing the window signals the script (SIGHUP); what ignores that, or has moved to a group of its own, is ended after it.
    private const string StopTemplate = """
        run="$HOME/.dcx-ops/runs/"__NAME__
        [ -d "$run" ] || { echo "This run is no longer on the host." >&2; exit 1; }
        id="$(screen -ls | awk -v name=__NAME__ '{ dot = index($1, "."); if (dot && substr($1, dot + 1) == name) { print $1; exit } }')"
        [ -n "$id" ] || { echo "The session has already ended." >&2; exit 1; }
        __TREE__
        pids="$(tree "$(cat "$run/pid")")"
        : > "$run/stopped"
        screen -S "$id" -X quit > /dev/null
        for signal in 0 TERM 0 0 0 KILL; do
          sleep 1
          alive=
          for pid in $pids; do
            kill -0 "$pid" 2> /dev/null && alive=1 && [ "$signal" != 0 ] && kill -s "$signal" "$pid" 2> /dev/null
          done
          [ -n "$alive" ] || break
        done
        echo "Stopped"
        """;

    /// <summary>tree PID: that process and everything it started.</summary>
    private const string TreeFunction = """
        tree() {
          ps -A -o pid= -o ppid= | awk -v root="$1" '
            { parent[$1] = $2 }
            END {
              for (pid in parent) {
                p = pid; depth = 0
                while (p != root && (p in parent) && depth++ < 100) p = parent[p]
                if (p == root) print pid
              }
            }'
        }
        """;

    private const string RemoveTemplate = """
        for name in __NAMES__; do
          if screen -ls | grep -q "[.]$name[[:space:]]"; then
            echo "$name is still running." >&2
            exit 1
          fi
          rm -rf -- "$HOME/.dcx-ops/runs/$name" || exit 1
        done
        """;

    // Ending the local ssh does not signal anything on the host, so the script notices the lost connection itself.
    private const string DirectTemplate = """
        __TREE__
        parents() { ps -o ppid= -p $$; ps -o ppid= -p $PPID; }
        connection="$(parents)"
        __ENV__
        cd __DIR__ || exit 1
        __COMMAND__ < /dev/null &
        child=$!
        while kill -0 "$child" 2> /dev/null; do
          if [ "$(parents)" != "$connection" ]; then
            kill $(tree "$child") 2> /dev/null
            exit 1
          fi
          sleep 1
        done
        wait "$child"
        """;

    /// <summary>Creates the run folder and starts the session; ends as soon as the script runs.</summary>
    /// <param name="info">One line that <see cref="List"/> gives back.</param>
    public static string Start(string name, ScriptCommand command, string info) => Fill(
        StartTemplate,
        ("__NAME__", QuoteName(name)),
        ("__INFO__", Shell.Quote(info)),
        ("__ENV__", Shell.Quote(Exports(command.Env))),
        ("__RUN__", Shell.Quote(Fill(
            RunTemplate,
            ("__DIR__", Shell.QuotePath(command.WorkingDirectory)),
            ("__DISPLAY__", Shell.Quote(command.Display)),
            ("__COMMAND__", command.ShellText)))));

    /// <summary>Output for <see cref="SessionListParser"/>.</summary>
    public static string List() => Fill(ListTemplate);

    /// <summary>Prints the log, goes on until the run has ended, and ends with its exit code.</summary>
    /// <param name="maxBytes">How much of what is already there; 0 = everything.</param>
    public static string Follow(string name, long maxBytes) =>
        Fill(FollowTemplate, ("__NAME__", QuoteName(name)), ("__MAX__", maxBytes.ToString()));

    public static string Stop(string name) => Fill(StopTemplate, ("__TREE__", Fill(TreeFunction)), ("__NAME__", QuoteName(name)));

    /// <summary>Deletes the folders of runs that have ended.</summary>
    public static string Remove(IEnumerable<string> names) => Fill(RemoveTemplate, ("__NAMES__", string.Join(' ', names.Select(QuoteName))));

    /// <summary>Runs a script without screen: it ends with the connection.</summary>
    public static string Direct(ScriptCommand command) => Fill(
        DirectTemplate,
        ("__TREE__", Fill(TreeFunction)),
        ("__ENV__", Exports(command.Env)),
        ("__DIR__", Shell.QuotePath(command.WorkingDirectory)),
        ("__COMMAND__", command.ShellText));

    private static string Exports(IReadOnlyDictionary<string, string> env) => string.Concat(env.Select(pair =>
        EnvNamePattern().IsMatch(pair.Key)
            ? $"export {pair.Key}={Shell.Quote(pair.Value)}\n"
            : throw new ArgumentException($"\"{pair.Key}\" is not a valid name for an environment variable.")));

    private static string QuoteName(string name) =>
        SessionNamePattern().IsMatch(name) ? name : throw new ArgumentException($"Not a session name: {name}");

    /// <summary>One pass, so a value that happens to contain a placeholder stays as it is.</summary>
    private static string Fill(string template, params (string Placeholder, string Value)[] values) =>
        PlaceholderPattern().Replace(template.ReplaceLineEndings("\n"), match => values.First(value => value.Placeholder == match.Value).Value);

    [GeneratedRegex("__[A-Z]+__")]
    private static partial Regex PlaceholderPattern();
}
