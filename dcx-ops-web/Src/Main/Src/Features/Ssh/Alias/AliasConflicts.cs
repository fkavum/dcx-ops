using System.Text.RegularExpressions;

namespace Main.Features.Ssh.Alias;

/// <summary>Looks for a name the user already uses for something else.</summary>
public static partial class AliasConflicts
{
    private const int MaxFiles = 60;

    [GeneratedRegex("""(?:^|[\s;&|])(?:source|\.)\s+("[^"]+"|'[^']+'|[^\s;&|]+)""")]
    private static partial Regex SourceCommand();

    /// <summary>Alias or function in one of the files, or in a file they load by a plain path. Text only: nothing is run.</summary>
    public static IEnumerable<string> InFiles(ShellSetup shell, IReadOnlyList<string> names, ShellEnvironment pc)
    {
        var waiting = new Queue<string>(shell.ReadFiles);
        HashSet<string> seen = [];
        while (waiting.TryDequeue(out string? path) && seen.Count < MaxFiles)
        {
            if (Read(path) is not { } file || !seen.Add(file.Path))
            {
                continue;
            }

            string[] lines = Outside(file.Text).Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith('#'))
                {
                    continue;
                }

                foreach (string name in names.Where(name => Defines(shell.Syntax, line, name)))
                {
                    yield return $"\"{name}\" is already defined in {path}: {Shorten(file.Decode(line))}";
                }

                if (shell.Syntax != EAliasSyntax.PowerShell)
                {
                    foreach (Match match in SourceCommand().Matches(line))
                    {
                        if (Expand(file.Decode(match.Groups[1].Value), pc) is { } loaded)
                        {
                            waiting.Enqueue(loaded);
                        }
                    }
                }
            }
        }

        if (shell.Syntax == EAliasSyntax.Fish)
        {
            foreach (string name in names)
            {
                string function = Path.Combine(pc.FishDir!, "functions", name + ".fish");
                if (File.Exists(function))
                {
                    yield return $"\"{name}\" is already a function: {function}";
                }
            }
        }
    }

    /// <summary>A program of this name.</summary>
    public static IEnumerable<string> OnPath(IReadOnlyList<string> names, ShellEnvironment pc)
    {
        string[] endings = pc.IsWindows ? [".exe", ".cmd", ".bat", ".com", ".ps1"] : [""];
        return
            from name in names
            let found = pc.PathDirs.SelectMany(dir => endings.Select(ending => Path.Combine(dir, name + ending))).FirstOrDefault(IsForeign)
            where found != null
            select $"\"{name}\" is already a program: {found}";
    }

    public static bool Defines(EAliasSyntax syntax, string line, string name)
    {
        string word = Regex.Escape(name);
        return syntax switch
        {
            EAliasSyntax.Sh => Regex.IsMatch(line, $@"\balias\s(?:.*\s)?{word}=") || Regex.IsMatch(line, $@"(?:^|[\s;&{{])(?:function\s+)?{word}\s*\(\s*\)")
                               || Regex.IsMatch(line, $@"\bfunction\s+{word}(?=[\s{{]|$)"),
            EAliasSyntax.Fish => Regex.IsMatch(line, $@"\b(?:alias|function|abbr)\s(?:.*\s)?{word}(?=[\s=;]|$)"),
            EAliasSyntax.PowerShell => Regex.IsMatch(line, $@"\bfunction\s+(?:global:|script:)?{word}(?=[\s({{]|$)", RegexOptions.IgnoreCase)
                                       || Regex.IsMatch(line, $@"\b(?:Set-Alias|New-Alias|sal|nal)\s(?:.*[\s'""])?{word}(?=[\s'""]|$)", RegexOptions.IgnoreCase),
            _ => false,
        };
    }

    private static bool IsForeign(string path) => File.Exists(path) && !(path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) && HasBlock(path));

    public static bool HasBlock(string path)
    {
        try
        {
            return Read(path) is { } file && ManagedBlock.Find(file.Text) != null;
        }
        catch (FormatException)
        {
            return true; // damaged, but ours
        }
    }

    private static ShellFile? Read(string path)
    {
        const int maxBytes = 2_000_000;
        try
        {
            return File.Exists(path) && new FileInfo(path).Length < maxBytes && ShellFile.Read(path) is { Exists: true } file ? file : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    private static string Outside(string text)
    {
        try
        {
            return ManagedBlock.Remove(text);
        }
        catch (FormatException)
        {
            return text;
        }
    }

    /// <summary>Null for a path only the shell could work out.</summary>
    private static string? Expand(string word, ShellEnvironment pc)
    {
        string path = word.Trim('"', '\'').Replace("${HOME}", pc.Home).Replace("$HOME", pc.Home);
        path = path.Replace("${ZDOTDIR:-" + pc.Home + "}", pc.ZshDir).Replace("$ZDOTDIR", pc.ZshDir);
        if (path.StartsWith("~/"))
        {
            path = pc.Home + path[1..];
        }

        return path.Contains('$') || path.Contains('*') || !Path.IsPathFullyQualified(path) ? null : path;
    }

    private static string Shorten(string line) => line.Length <= 100 ? line : line[..100] + "…";
}
