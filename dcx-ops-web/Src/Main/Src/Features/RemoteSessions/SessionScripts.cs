using System.Text;
using System.Text.RegularExpressions;
using Main.Features.Scripts;
using Main.Features.Ssh.Contracts;

namespace Main.Features.RemoteSessions;

/// <summary>
/// The bash programs that run on a host. They are sent through the input of "bash -s", so no text passes a second shell and
/// nothing shows up in the host's process list. Everything about a run is in one folder on the host, ~/.dcx-ops/runs/&lt;session&gt;:
/// info (JSON), run.sh, screenrc, output.log, pid, and at the end "exit" (the exit code) or "stopped".
/// The host is the only place that knows; the app stores only whose end it shall tell (<see cref="RunNotices"/>), and finds its runs again after a restart.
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
    // Secrets go through a pipe with a name, so they are never in a file: this end waits until run.sh takes them, or is ended. In screen's own
    // environment they would stay readable for as long as the session lives.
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
        feeder=
        trap '[ -z "$feeder" ] || { kill "$feeder"; wait "$feeder"; } 2> /dev/null' EXIT
        __FEED__
        printf '%s\n' 'startup_message off' "logfile \"$run/output.log\"" 'logfile flush 1' 'deflog on' 'defscrollback 10000' > "$run/screenrc"
        export DCX_OPS_RUN="$run"
        screen -c "$run/screenrc" -dmS __NAME__ "${SHELL:-/bin/bash}" -lic 'exec bash "$DCX_OPS_RUN/run.sh"' < /dev/null > "$run/start.log" 2>&1 \
          || fail "screen could not start the session: $(cat "$run/start.log")"
        for _ in $(seq 1 60); do
          [ -s "$run/pid" ] && break
          sleep 0.25
        done
        [ -s "$run/pid" ] || { cat "$run/output.log" >&2; screen -S __NAME__ -X quit > /dev/null; fail "The script did not start within 15 seconds."; }
        if [ -n "$feeder" ]; then
          for _ in $(seq 1 100); do
            kill -0 "$feeder" 2> /dev/null && [ ! -f "$run/exit" ] || break
            sleep 0.25
          done
          rm -f "$run/secrets"
        fi
        echo "Started screen session "__NAME__
        """;

    private const string FeedTemplate = """
        __VALUES__
        mkfifo "$run/secrets" || fail "The secrets cannot be passed on: no pipe in $run."
        ( printf '%s\0' __NAMES__ > "$run/secrets" ) 2> /dev/null &
        feeder=$!
        unset __UNSET__
        """;

    // Each value ends with a zero byte, the only one it cannot hold: it may have several lines.
    // Read here and not in run.sh itself, so that only the script has them. "<>" does not wait for the other end when that is gone.
    private const string TakeTemplate = """
        (
          [ -p "$run/secrets" ] && exec 3<> "$run/secrets" || { echo "The secrets did not arrive."; exit 1; }
          for name in __NAMES__; do
            IFS= read -r -d '' -t 20 -u 3 "$name" || { echo "The secrets did not arrive."; exit 1; }
          done
          exec 3>&-
          rm -f "$run/secrets"
          export __EXPORTS__
          exec __COMMAND__
        )
        """;

    // The trap: Ctrl-C ends the script, and this one still writes down its exit code.
    private const string RunTemplate = """
        run="$DCX_OPS_RUN"
        unset DCX_OPS_RUN
        echo $$ > "$run/pid"
        trap : INT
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

    // The sessions are listed before the files are read: a script writes its exit code first, and then its session ends.
    // The log goes as base64, so nothing in it can look like an answer of this program.
    private const string CheckTemplate = """
        echo "@check"
        echo "@now $(date +%s)"
        command -v screen > /dev/null || { echo "The program screen is not there." >&2; exit 1; }
        screens="$(screen -ls)"
        time_of() { stat -c %Y "$1" 2> /dev/null || stat -f %m "$1" 2> /dev/null; }
        for name in __NAMES__; do
          run="$HOME/.dcx-ops/runs/$name"
          echo "@run $name"
          [ -d "$run" ] || { echo "@gone"; continue; }
          bytes=400
          if [ -f "$run/exit" ]; then
            echo "@exit $(cat "$run/exit")"
            echo "@end $(time_of "$run/exit")"
          fi
          [ -f "$run/stopped" ] && echo "@stopped"
          if printf '%s\n' "$screens" | grep "[.]$name[[:space:]]" | grep -qv "(Dead"; then echo "@alive"; else bytes=16384; fi
          [ -f "$run/exit" ] && bytes=16384
          echo "@info $(cat "$run/info")"
          echo "@start $(time_of "$run/info")"
          echo "@log $(time_of "$run/output.log")"
          [ "$(($(wc -c < "$run/output.log")))" -gt "$bytes" ] && echo "@cut"
          echo "@tail $(tail -c "$bytes" "$run/output.log" | base64 | tr -d '\n')"
        done
        echo "@done"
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
        __FIND__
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

    /// <summary>Sets "run" and "id", the session's full name, or ends.</summary>
    private const string FindTemplate = """
        run="$HOME/.dcx-ops/runs/"__NAME__
        [ -d "$run" ] || { echo "This run is no longer on the host." >&2; exit 1; }
        id="$(screen -ls | awk -v name=__NAME__ '{ dot = index($1, "."); if (dot && substr($1, dot + 1) == name) { print $1; exit } }')"
        [ -n "$id" ] || { echo "The session has already ended." >&2; exit 1; }
        """;

    // The old screen of macOS has no way to take keys from its input, and "stuff" would show them in the list of processes. So: a file that
    // only this user can read, for as long as screen needs to read it. "readreg" and "paste" take every byte as it is, "stuff" does not.
    // screen does not say when it has read the file, but it works in order: the screenshot is there afterwards. "-p 0": without it, a
    // session that nobody has attached to yet has no current window. "~" is a register that nobody uses by accident.
    private const string InputTemplate = """
        umask 077
        __FIND__
        { [ -f "$run/exit" ] || [ -f "$run/stopped" ]; } && { echo "The run has already ended." >&2; exit 1; }
        __CHECK__
        dir="$(mktemp -d "${TMPDIR:-/tmp}/dcx-ops.XXXXXX")" || exit 1
        trap 'rm -rf -- "$dir"' EXIT
        trap 'exit 1' HUP INT TERM
        printf '__KEYS__' > "$dir/keys" || exit 1
        keys() { screen -S "$id" -p 0 -X "$@" > /dev/null; }
        keys readreg '~' "$dir/keys"
        keys hardcopy "$dir/read"
        for _ in $(seq 1 50); do
          [ -e "$dir/read" ] && break
          sleep 0.1
        done
        rm -f "$dir/keys"
        [ -e "$dir/read" ] && keys paste '~'
        keys readreg '~' /dev/null
        [ -e "$dir/read" ] || { echo "The session did not take the input." >&2; exit 1; }
        """;

    /// <summary>While the terminal shows what is typed, a password would be in the log. A program that asks for one switches that off.</summary>
    private const string HiddenCheck = """
        tty="$(ps -o tty= -p "$(cat "$run/pid")" | tr -d ' ')"
        case " $(stty -a 2> /dev/null < "/dev/$tty" | tr '\n;' '  ') " in
          *" echo "*) echo "Nothing asks for a hidden answer now: the terminal would show what you send, and the log would keep it." >&2; exit __SHOWN__ ;;
        esac
        """;

    /// <summary>Exit code of <see cref="Input"/>: not sent, because it would be shown.</summary>
    public const int WouldBeShown = 9;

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
        __VALUES__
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
        ("__FEED__", command.Secrets.Count == 0 ? "" : Fill(
            FeedTemplate,
            ("__VALUES__", SecretValues(command)),
            ("__NAMES__", string.Join(' ', SecretNames(command).Select(name => $"\"${name}\""))),
            ("__UNSET__", string.Join(' ', SecretNames(command))))),
        ("__RUN__", Shell.Quote(Fill(
            RunTemplate,
            ("__DIR__", Shell.QuotePath(command.WorkingDirectory)),
            ("__DISPLAY__", Shell.Quote(command.Display)),
            ("__COMMAND__", command.Secrets.Count == 0 ? command.ShellText : Fill(
                TakeTemplate,
                ("__NAMES__", string.Join(' ', SecretNames(command))),
                ("__EXPORTS__", SecretExports(command)),
                ("__COMMAND__", command.ShellText)))))));

    /// <summary>Output for <see cref="SessionListParser"/>.</summary>
    public static string List() => Fill(ListTemplate);

    /// <summary>State and last output of certain runs, for <see cref="RunCheck.ParseAll"/>.</summary>
    public static string Check(IEnumerable<string> names) => Fill(CheckTemplate, ("__NAMES__", string.Join(' ', names.Select(QuoteName))));

    /// <summary>Prints the log, goes on until the run has ended, and ends with its exit code.</summary>
    /// <param name="maxBytes">How much of what is already there; 0 = everything.</param>
    public static string Follow(string name, long maxBytes) =>
        Fill(FollowTemplate, ("__NAME__", QuoteName(name)), ("__MAX__", maxBytes.ToString()));

    public static string Stop(string name) => Fill(StopTemplate, ("__TREE__", Fill(TreeFunction)), ("__FIND__", Fill(FindTemplate, ("__NAME__", QuoteName(name)))));

    /// <summary>Types into the terminal of a run.</summary>
    /// <param name="hidden">Not when the terminal would show it, see <see cref="WouldBeShown"/>.</param>
    public static string Input(string name, ReadOnlySpan<byte> keys, bool hidden)
    {
        // As \ooo, also what is a letter: nothing then has a meaning for bash or printf, and an old bash keeps every byte.
        var text = new StringBuilder(keys.Length * 4);
        foreach (byte key in keys)
        {
            text.Append('\\').Append(Convert.ToString(key, 8).PadLeft(3, '0'));
        }

        return Fill(
            InputTemplate,
            ("__FIND__", Fill(FindTemplate, ("__NAME__", QuoteName(name)))),
            ("__CHECK__", hidden ? Fill(HiddenCheck, ("__SHOWN__", WouldBeShown.ToString())) : ""),
            ("__KEYS__", text.ToString()));
    }

    /// <summary>Deletes the folders of runs that have ended.</summary>
    public static string Remove(IEnumerable<string> names) => Fill(RemoveTemplate, ("__NAMES__", string.Join(' ', names.Select(QuoteName))));

    /// <summary>Runs a script without screen: it ends with the connection.</summary>
    public static string Direct(ScriptCommand command) => Fill(
        DirectTemplate,
        ("__TREE__", Fill(TreeFunction)),
        ("__ENV__", Exports(command.Env)),
        ("__VALUES__", SecretValues(command)),
        ("__DIR__", Shell.QuotePath(command.WorkingDirectory)),
        // By variable: bash prints the text of a command that was killed.
        ("__COMMAND__", command.Secrets.Count == 0 ? command.ShellText : $"( export {SecretExports(command)}; exec {command.ShellText} )"));

    /// <summary>Names of our own for the values, not exported: only the script itself gets them, under the names it knows.</summary>
    private static IEnumerable<string> SecretNames(ScriptCommand command) => Enumerable.Range(0, command.Secrets.Count).Select(i => $"DCX_OPS_SECRET_{i}");

    private static string SecretValues(ScriptCommand command) =>
        string.Join('\n', SecretNames(command).Zip(command.Secrets.Values, (name, value) => $"{name}={Shell.Quote(value)}"));

    private static string SecretExports(ScriptCommand command) => string.Join(' ', command.Secrets.Keys.Zip(SecretNames(command), (variable, name) =>
        EnvNamePattern().IsMatch(variable) ? $"{variable}=\"${name}\"" : throw new ArgumentException($"\"{variable}\" is not a valid name for an environment variable.")));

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
