using System.Text.RegularExpressions;

namespace Main.Core.Config;

/// <summary>
/// The date inside the path of a log file: %DATE% is today as yyyyMMdd, %DATE:yyyy-MM-dd% another order. Allowed in it are
/// yyyy, yy, MM, dd and the characters - _ .
/// </summary>
public static partial class LogPath
{
    [GeneratedRegex(@"%DATE(?::(?<format>[^%]*))?%")]
    public static partial Regex DateToken();

    [GeneratedRegex(@"^(?:yyyy|yy|MM|dd|[-_.])+\z")]
    private static partial Regex Format();

    [GeneratedRegex("yyyy|yy|MM|dd")]
    private static partial Regex Part();

    /// <summary>Null when every date in it can be used.</summary>
    public static string? FindProblem(string path) => DateToken().Matches(path).FirstOrDefault(match => match.Groups["format"].Success && !Format().IsMatch(match.Groups["format"].Value)) is { } bad
        ? $"{bad.Value}: a date may only hold yyyy, yy, MM, dd and the characters - _ ."
        : null;

    public static string Fill(string path, DateTime now) => DateToken().Replace(path, match => Replace(match, part => now.ToString(part == "yy" ? "yy" : part, System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>What the "date" program of a host is asked for.</summary>
    public static string ToDateProgram(Match token) => "+" + Replace(token, part => part switch { "yyyy" => "%Y", "yy" => "%y", "MM" => "%m", _ => "%d" });

    private static string Replace(Match token, Func<string, string> value) =>
        Part().Replace(token.Groups["format"].Success ? token.Groups["format"].Value : "yyyyMMdd", part => value(part.Value));
}
