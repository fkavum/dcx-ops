using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Streams;
using Main.Features.Logs;

namespace Main.Features.RemoteSessions;

/// <summary>How a run is, as <see cref="SessionScripts.Check"/> found it. Times are those of the host.</summary>
/// <param name="State">Null: its folder is not there.</param>
public sealed partial record RunCheck(string Name, ERunState? State)
{
    public SessionLabel? Label { get; init; }
    public int? ExitCode { get; init; }

    /// <summary>From its start to its end, or to its last output when it left no exit code.</summary>
    public TimeSpan Took { get; init; }

    /// <summary>How long ago it ended.</summary>
    public TimeSpan EndedAgo { get; init; }

    /// <summary>Since the last output.</summary>
    public TimeSpan Quiet { get; init; }

    /// <summary>The end of the log, as the terminal showed it, without what the app itself writes there.</summary>
    public string Tail { get; init; } = "";

    /// <summary>Longer than a program usually thinks before it writes the rest of a line.</summary>
    private static readonly TimeSpan LongQuiet = TimeSpan.FromSeconds(45);

    [GeneratedRegex(@"(?:[?:]|[\[(]\s*y(?:es)?\s*/\s*no?\b[^\])]*[\])])\s*[>:]?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionPattern();

    [GeneratedRegex(@"\n*\[exit code \d+\]\n*$")]
    private static partial Regex ExitLine();

    /// <summary>
    /// The unfinished last line when it ends like a question and nothing came after it for a while. A guess, as on the page, but a stricter one:
    /// nobody is looking who could judge it.
    /// </summary>
    public string? Question
    {
        get
        {
            string last = Tail[(Tail.LastIndexOf('\n') + 1)..].Trim();
            return State == ERunState.Running && Quiet >= LongQuiet && last.Length > 0 && QuestionPattern().IsMatch(last) ? last : null;
        }
    }

    public static IReadOnlyList<RunCheck> ParseAll(string output)
    {
        List<Dictionary<string, string>> runs = [];
        string now = "";
        bool hasStarted = false;
        foreach (string line in output.Split('\n').Select(line => line.TrimEnd('\r')))
        {
            // Whatever a login prints comes before this.
            hasStarted |= line == "@check";
            int space = line.IndexOf(' ');
            (string key, string value) = space < 0 ? (line, "") : (line[..space], line[(space + 1)..]);
            if (!hasStarted || !key.StartsWith('@'))
            {
                continue;
            }

            if (key == "@now")
            {
                now = value;
            }
            else if (key == "@run")
            {
                runs.Add(new Dictionary<string, string> { [key] = value });
            }
            else if (runs.Count > 0)
            {
                runs[^1][key] = value;
            }
        }

        // The last line says that nothing is missing.
        return output.TrimEnd().EndsWith("@done", StringComparison.Ordinal) ? runs.Select(run => Read(run, Number(now))).ToList()
            : throw new FormatException("The answer of the host is not complete.");
    }

    private static RunCheck Read(Dictionary<string, string> run, long now)
    {
        string name = run["@run"];
        if (run.ContainsKey("@gone"))
        {
            return new RunCheck(name, null);
        }

        int? exitCode = int.TryParse(run.GetValueOrDefault("@exit"), out int code) ? code : null;
        // "stopped" first, unlike in the list: a script may still leave an exit code when it is stopped.
        ERunState state = run.ContainsKey("@stopped") ? ERunState.Cancelled
            : exitCode == 0 ? ERunState.Succeeded
            : exitCode != null ? ERunState.Failed
            : run.ContainsKey("@alive") ? ERunState.Running : ERunState.Interrupted;
        long lastOutput = Number(run.GetValueOrDefault("@log")), end = run.TryGetValue("@end", out string? ended) ? Number(ended) : lastOutput;
        return new RunCheck(name, state)
        {
            Label = ReadLabel(run.GetValueOrDefault("@info", "")),
            ExitCode = exitCode,
            Took = Between(Number(run.GetValueOrDefault("@start")), end),
            EndedAgo = Between(end, now),
            Quiet = Between(lastOutput, now),
            Tail = ReadTail(run.GetValueOrDefault("@tail", ""), run.ContainsKey("@cut")),
        };

        static TimeSpan Between(long from, long to) => from <= 0 || to <= from ? TimeSpan.Zero : TimeSpan.FromSeconds(to - from);
    }

    private static long Number(string? text) => long.TryParse(text, out long number) ? number : 0;

    private static SessionLabel? ReadLabel(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SessionLabel>(json, AppJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <param name="isCut">The first line is not whole. It goes: half a password would not be known as one.</param>
    private static string ReadTail(string base64, bool isCut)
    {
        byte[] bytes = new byte[base64.Length];
        string text = Convert.TryFromBase64String(base64, bytes, out int count) ? Encoding.UTF8.GetString(bytes, 0, count) : "";
        if (isCut)
        {
            int end = text.IndexOf('\n');
            text = end < 0 ? "" : text[(end + 1)..];
        }

        // Of a progress line that is written over, what was there last.
        IEnumerable<string> lines = text.Replace("\r\n", "\n").Split('\n').Select(line => LogText.Clean(line.TrimEnd('\r').Split('\r')[^1]));
        return ExitLine().Replace(string.Join('\n', lines), "");
    }
}
