using System.Text.RegularExpressions;

namespace Main.Features.Ssh.Alias;

/// <summary>The only text of the user that gets into a shell's startup file.</summary>
public static partial class AliasName
{
    public const string Default = "sshf";

    // Words the shells keep for themselves, or that would make a terminal hard to use when they mean something else.
    private static readonly HashSet<string> Taken = new((
        "ssh scp sftp git dcx sudo "
        + "alias and autoload bg begin bind break builtin caller case catch cd chdir class command compgen complete continue coproc copy data declare "
        + "default del dir dirs disown do done echo elif else elseif enable end endlocal enum erase esac eval exec exit export false fc fg fi filter "
        + "finally for foreach from function functions getopts goto hash help hidden history if in integer jobs kill let local logout ls md mkdir "
        + "mapfile mklink move nocorrect noglob not or param path pause popd print printf process prompt pushd pwd rd read readarray readonly rehash rem ren "
        + "rename repeat return rm rmdir sched select set setlocal setopt shift shopt source start static string suspend switch test then throw time "
        + "times title trap true try type typeset ulimit umask unalias unfunction unhash unlimit unset unsetopt until using var ver verify vol wait "
        + "whence where which while workflow zcompile zle zmodload zstyle con prn aux nul").Split(' '), StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_-]{0,31}\z")]
    private static partial Regex Pattern();

    [GeneratedRegex(@"\A(com|lpt)[0-9]\z", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsDevice();

    /// <summary>Null when it can be used.</summary>
    public static string? FindProblem(string? name) => name switch
    {
        null or "" => "Give the alias a name.",
        _ when !Pattern().IsMatch(name) => "The name may have only letters, digits, '_' and '-', must start with a letter, and be at most 32 long.",
        _ when Taken.Contains(name) || WindowsDevice().IsMatch(name) => $"\"{name}\" already means something in a terminal; choose another name.",
        _ => null,
    };

    /// <summary>The names for ssh and, when wanted, scp and sftp: sshf, scpf, sftpf.</summary>
    public static IReadOnlyList<(string Name, string Program)> All(string name, bool withCopy)
    {
        return withCopy ? [(name, "ssh"), (Twin("scp"), "scp"), (Twin("sftp"), "sftp")] : [(name, "ssh")];

        string Twin(string program) => name.StartsWith("ssh", StringComparison.OrdinalIgnoreCase) ? program + name[3..] : $"{program}-{name}";
    }
}
