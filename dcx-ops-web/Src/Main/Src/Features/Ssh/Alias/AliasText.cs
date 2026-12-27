using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh.Alias;

public enum EAliasSyntax
{
    /// <summary>zsh and bash.</summary>
    Sh,
    Fish,
    PowerShell,
    Cmd,
}

/// <summary>The lines of the block, per kind of shell.</summary>
public static partial class AliasText
{
    [GeneratedRegex("^(?:alias|function) ([A-Za-z0-9_-]+)")]
    private static partial Regex Definition();

    [GeneratedRegex("^[A-Za-z0-9_@%+=:,./-]+$")]
    private static partial Regex Plain();

    [GeneratedRegex("DCX Ops created this file(?: and ([0-9]+) folders?)?;")]
    private static partial Regex CreatedNote();

    /// <param name="createdFolders">Null when the file existed before; else how many folders are made for it.</param>
    public static string Generate(
        EAliasSyntax syntax, IReadOnlyList<(string Name, string Program)> aliases, string configFile, bool configExists, int? createdFolders, string newLine)
    {
        string comment = syntax == EAliasSyntax.Cmd ? "@rem" : "#";
        List<string> lines =
        [
            $"{comment} {ManagedBlock.Begin}",
            $"{comment} Set and removed in DCX Ops, General / Hosts / SSH. Changes between these lines are overwritten.",
        ];
        if (createdFolders is { } folders)
        {
            string made = folders switch { 0 => "", 1 => " and 1 folder", _ => $" and {folders} folders" };
            lines.Add($"{comment} DCX Ops created this file{made}; Remove deletes it when nothing else is in it.");
        }

        if (!configExists)
        {
            lines.Add($"{comment} The ssh config did not exist yet when this was written. DCX Ops writes it with the first key or host.");
        }

        // A shell that does not know Windows line breaks would take the \r for a part of the command; after a "#" it does not matter.
        string lineEnd = syntax == EAliasSyntax.Sh && newLine == "\r\n" ? " #" : "";
        lines.AddRange(aliases.Select(alias => Command(syntax, alias.Name, alias.Program, configFile) + lineEnd));
        if (syntax == EAliasSyntax.Cmd)
        {
            lines.Add("@exit /b %ERRORLEVEL%");
        }

        lines.Add($"{comment} {ManagedBlock.End}");
        return string.Join(newLine, lines);
    }

    /// <summary>Without the comments, which say nothing about whether the block is up to date.</summary>
    public static IReadOnlyList<string> CommandsOf(string block) =>
        block.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0 && line[0] != '#' && !line.StartsWith("@rem") && !line.StartsWith("@exit")).ToList();

    /// <summary>What the block defines. Empty for cmd, where the file has the name.</summary>
    public static IReadOnlyList<string> NamesIn(string block) =>
        CommandsOf(block).Select(line => Definition().Match(line)).Where(match => match.Success).Select(match => match.Groups[1].Value).ToList();

    /// <summary>The folders made for the file, or null when the file was there before.</summary>
    public static int? CreatedFoldersOf(string block) => CreatedNote().Match(block) is { Success: true } match
        ? match.Groups[1].Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0
        : null;

    /// <summary>Why the path cannot be written in this syntax; null when it can.</summary>
    public static string? FindPathProblem(EAliasSyntax syntax, string configFile, string home) => configFile.Any(char.IsControl)
        ? "The path of the ssh config has a control character in it."
        : syntax == EAliasSyntax.Cmd && !Ascii.IsValid(CmdPath(configFile, home))
            ? $"cmd.exe cannot be given a path with these letters reliably: {configFile}"
            : null;

    /// <summary>
    /// cmd.exe reads a batch file in the code page of the console. A user folder with other letters is therefore not written out.
    /// </summary>
    public static string CmdPath(string configFile, string home) =>
        !Ascii.IsValid(configFile) && configFile.StartsWith(home + '\\', StringComparison.OrdinalIgnoreCase)
            ? "%USERPROFILE%" + configFile[home.Length..].Replace("%", "%%")
            : configFile.Replace("%", "%%");

    private static string Command(EAliasSyntax syntax, string name, string program, string configFile) => syntax switch
    {
        EAliasSyntax.Sh => $"alias {name}={Shell.Quote($"{program} -F {ShWord(configFile)}")}",
        // "wraps" gives it the completion of the program.
        EAliasSyntax.Fish => $"function {name} --wraps {program} --description 'DCX Ops: {program} with its config'; {program} -F {FishWord(configFile)} $argv; end",
        EAliasSyntax.PowerShell => $"function {name} {{ if ($MyInvocation.ExpectingInput) {{ $input | & {program} -F {PowerShellWord(configFile)} @args }} else {{ & {program} -F {PowerShellWord(configFile)} @args }} }}",
        EAliasSyntax.Cmd => $"@{program} -F \"{configFile}\" %*",
        _ => throw new ArgumentOutOfRangeException(nameof(syntax)),
    };

    private static string ShWord(string path) => Plain().IsMatch(path) ? path : '"' + Regex.Replace(path, "[\\\\\"$`]", @"\$0") + '"';

    private static string FishWord(string path) => "'" + path.Replace(@"\", @"\\").Replace("'", @"\'") + "'";

    /// <summary>Only ASCII: Windows PowerShell 5 reads a profile in the code page of the PC, PowerShell 7 as UTF-8.</summary>
    private static string PowerShellWord(string path)
    {
        if (Ascii.IsValid(path))
        {
            return "'" + path.Replace("'", "''") + "'";
        }

        var text = new StringBuilder("\"");
        foreach (char c in path)
        {
            text.Append(c switch
            {
                '`' or '"' or '$' => $"`{c}",
                > '\x7f' => $"$([char]0x{(int)c:x4})",
                _ => c.ToString(),
            });
        }

        return text.Append('"').ToString();
    }
}
