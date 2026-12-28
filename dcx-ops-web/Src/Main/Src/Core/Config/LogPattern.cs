using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Main.Core.Config;

/// <summary>
/// Plain text or a regular expression that is looked for in log lines. Whatever somebody typed, a line cannot hold up the one who reads the log:
/// expressions run in an engine whose time only grows with the length of the line. The few that need the other engine (looking ahead or back,
/// references to groups) have a time limit, and are refused when a short line can already make them slow.
/// </summary>
public sealed class LogPattern
{
    public const int MaxLength = 1000;

    /// <summary>For one line. Only the engine that can be slow gets near it.</summary>
    internal static readonly TimeSpan TimeLimit = TimeSpan.FromMilliseconds(100);

    private static readonly ConcurrentDictionary<(string, bool), string?> Known = new();

    private readonly string _text;
    private readonly StringComparison _comparison;
    private readonly Regex? _regex;

    /// <exception cref="ArgumentException">See <see cref="FindProblem"/>.</exception>
    public LogPattern(string text, bool isRegex, bool matchCase)
    {
        _text = text;
        _comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        _regex = isRegex ? Compile(text, matchCase) : null;
    }

    /// <summary>The first place where it is found; null when it is not.</summary>
    /// <exception cref="RegexMatchTimeoutException">It took too long for this line.</exception>
    public (int Index, int Length)? Find(string line)
    {
        if (_regex == null)
        {
            int index = line.IndexOf(_text, _comparison);
            return index < 0 ? null : (index, _text.Length);
        }

        Match match = _regex.Match(line);
        return match.Success ? (match.Index, match.Length) : null;
    }

    /// <summary>Why it cannot be used, for the field it was typed in; null when it can.</summary>
    public static string? FindProblem(string text, bool isRegex, bool matchCase)
    {
        if (text.Length > MaxLength)
        {
            return $"at most {MaxLength} characters";
        }

        if (!isRegex)
        {
            return null;
        }

        // The config is checked at every change; what was said about a pattern stays right.
        if (Known.Count > 1000)
        {
            Known.Clear();
        }

        return Known.GetOrAdd((text, matchCase), static key => Examine(key.Item1, key.Item2));
    }

    private static string? Examine(string text, bool matchCase)
    {
        Regex regex;
        try
        {
            regex = Compile(text, matchCase);
        }
        catch (ArgumentException e)
        {
            string reason = e.Message.Contains(". ") ? e.Message[(e.Message.IndexOf(". ", StringComparison.Ordinal) + 2)..] : e.Message;
            return $"is not a regular expression: {reason.TrimEnd('.')}";
        }

        if (regex.Match("").Success)
        {
            return "matches every line, even an empty one";
        }

        return regex.Options.HasFlag(RegexOptions.NonBacktracking) || Probes(text).All(probe => IsQuick(regex, probe))
            ? null : "can take very long on some lines: avoid a repetition inside a repetition, like (a+)+";
    }

    private static Regex Compile(string text, bool matchCase)
    {
        RegexOptions options = RegexOptions.CultureInvariant | (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
        try
        {
            return new Regex(text, options | RegexOptions.NonBacktracking, TimeLimit);
        }
        catch (NotSupportedException)
        {
            return new Regex(text, options, TimeLimit);
        }
    }

    /// <summary>Lines that nearly match are the slow ones: one character of the pattern many times, then something else.</summary>
    private static IEnumerable<string> Probes(string text) => text.Where(char.IsLetterOrDigit).Concat("a1 ./_-:").Distinct().Take(40)
        .SelectMany(sign => new[] { new string(sign, 60) + "\u0001", string.Concat(Enumerable.Repeat($"{sign} ", 30)) + "\u0001" });

    private static bool IsQuick(Regex regex, string line)
    {
        // Twice, because the PC may just have been busy.
        for (int i = 0; i < 2; i++)
        {
            try
            {
                regex.Match(line);
                return true;
            }
            catch (RegexMatchTimeoutException)
            {
            }
        }

        return false;
    }
}
