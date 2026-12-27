namespace Main.Features.Ssh.Contracts;

/// <summary>Quoting for the text given to <see cref="ISshCommandBuilder.BuildCommand"/>.</summary>
public static class Shell
{
    /// <summary>One literal argument: nothing in it is expanded.</summary>
    public static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    /// <summary>Like <see cref="Quote"/>, but a leading "~/" still means the home folder of the host the command runs on.</summary>
    public static string QuotePath(string path) => path switch
    {
        "~" => "~",
        _ when path.StartsWith("~/") => "~/" + Quote(path[2..]),
        _ => Quote(path),
    };

    /// <summary>A program with literal arguments.</summary>
    public static string Join(params string[] args) => string.Join(' ', args.Select(Quote));
}
