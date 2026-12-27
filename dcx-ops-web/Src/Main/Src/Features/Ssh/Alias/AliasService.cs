using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh.Alias;

/// <summary>
/// "sshf": ssh with the app's config, as a command in the user's terminals. Its state is read from the files it is written to; nothing
/// is stored elsewhere.
/// </summary>
public sealed class AliasService(IConfigStore configStore, IShellEnvironmentReader environment, AppPaths paths)
{
    private readonly SemaphoreSlim _writeLock = new(1);

    /// <summary>A block that is there now. <see cref="Text"/> null: its markers are damaged.</summary>
    private sealed record Found(string Path, ShellFile? File, string? Text, IReadOnlyList<string> Names, string? Problem);

    private sealed record Step(AliasFileChange Change, ShellFile File, string NewText, int? CreatedFolders);

    private string BackupDir => Path.Combine(paths.DataDir, "shell-backup");

    public async Task<AliasStatus> GetStatusAsync()
    {
        SshHome home = SshHome.Of(configStore.Config);
        ShellEnvironment pc = await environment.ReadAsync();
        IReadOnlyList<ShellSetup> shells = ShellSetup.Of(pc);
        List<Found> commandFiles = CommandFiles(pc);
        ILookup<EAliasShell, Found> found = shells
            .SelectMany(shell => FilesOf(shell).Select(file => (shell.Id, File: file)))
            .ToLookup(pair => pair.Id, pair => pair.File);

        // For cmd the names are spread over files, the one for ssh being the one that starts ssh.
        IReadOnlyList<string> names = found.SelectMany(group => group).FirstOrDefault(file => file.Names.Count > 0 && !IsCommandFile(file))?.Names
                                      ?? commandFiles.Where(file => file.Names.Count > 0).OrderByDescending(IsForSsh).Select(file => file.Names[0]).ToList();
        string name = names.Count > 0 ? names[0] : AliasName.Default;
        bool withCopy = names.Count > 1;

        return new AliasStatus(name, withCopy, home.ConfigFile, File.Exists(home.ConfigFile), shells.Select(Describe).ToList());

        IEnumerable<Found> FilesOf(ShellSetup shell) => FindBlocks(shell.Files).Concat(shell.CommandDir == null ? [] : commandFiles);

        AliasShellStatus Describe(ShellSetup shell)
        {
            List<Found> own = found[shell.Id].ToList();
            string? broken = own.FirstOrDefault(file => file.Problem != null)?.Problem;
            EAliasState state = broken != null ? EAliasState.Broken
                : own.Count == 0 ? EAliasState.NotSet
                // A profile that may not run any more shows an error in every new PowerShell.
                : shell.CommandDir != null && own.Any(file => !IsCommandFile(file)) ? EAliasState.Outdated
                : AliasName.FindProblem(name) == null && shell.Targets(name, withCopy).All(IsCurrent) ? EAliasState.Set
                : EAliasState.Outdated;
            return new AliasShellStatus(
                shell.Id, shell.Title, state, own.Select(file => file.Path).ToList(),
                own.Where(file => file.Text != null).SelectMany(file => AliasText.CommandsOf(file.File!.Decode(file.Text!))).Distinct().ToList(),
                shell.IsUsed && shell.Problem == null, broken ?? shell.Problem ?? shell.Note, ReloadCommand(shell));

            bool IsCurrent(AliasTarget target) => own.FirstOrDefault(file => file.Path == target.Path) is { File: { } file, Text: { } text }
                                                  && IsSame(file, text, Generate(target, file, pc, home, null));
        }
    }

    /// <summary>What <see cref="ApplyAsync"/> would do. Changes nothing.</summary>
    public async Task<AliasPlan> PlanAsync(AliasRequest request)
    {
        (List<Step> steps, List<string> problems) = MakePlan(request, await environment.ReadAsync());
        return new AliasPlan(steps.Select(step => step.Change).ToList(), problems, BackupDir);
    }

    public async Task<AliasStatus> ApplyAsync(AliasRequest request)
    {
        await _writeLock.WaitAsync();
        try
        {
            (List<Step> steps, List<string> problems) = MakePlan(request, await environment.ReadAsync());
            if (problems.Count > 0)
            {
                throw ApiException.Conflict(string.Join("\n", problems));
            }

            // Everything that can be found out before the first change is.
            foreach (Step step in steps.Where(step => step.File.Exists))
            {
                Try(step, () => step.File.Open().Dispose());
            }

            foreach (Step step in steps)
            {
                Try(step, () => Write(step));
            }
        }
        finally
        {
            _writeLock.Release();
        }

        return await GetStatusAsync();
    }

    private (List<Step> Steps, List<string> Problems) MakePlan(AliasRequest request, ShellEnvironment pc)
    {
        if (configStore.Current is { Status: EConfigStatus.Invalid } broken)
        {
            throw ApiException.Conflict($"The config file cannot be read. Correct it first: {broken.Error}");
        }

        SshHome home = SshHome.Of(configStore.Config);
        IReadOnlyList<ShellSetup> all = ShellSetup.Of(pc);
        List<ShellSetup> chosen = all.Where(shell => request.Shells?.Contains(shell.Id) == true).ToList();
        List<Step> steps = [];
        List<string> problems = [];
        HashSet<string> wanted = [];
        if (chosen.Count > 0)
        {
            if (AliasName.FindProblem(request.Name) is { } nameProblem)
            {
                return ([], [nameProblem]);
            }

            IReadOnlyList<string> names = AliasName.All(request.Name!, request.WithCopy).Select(alias => alias.Name).ToList();
            problems.AddRange(chosen.Select(shell => shell.Problem).OfType<string>());
            problems.AddRange(AliasConflicts.OnPath(names, pc));
            problems.AddRange(chosen.SelectMany(shell => AliasConflicts.InFiles(shell, names, pc)));

            foreach (AliasTarget target in chosen.SelectMany(shell => shell.Targets(request.Name!, request.WithCopy)))
            {
                if (AliasText.FindPathProblem(target.Syntax, home.ConfigFile, pc.Home) is { } pathProblem)
                {
                    problems.Add(pathProblem);
                    continue;
                }

                Examine(target.Path, file =>
                {
                    // Two names may be links to the same file.
                    if (wanted.Add(file.Path) && PlanWrite(target, file, pc, home) is { } step)
                    {
                        steps.Add(step);
                    }
                });
            }
        }

        foreach (string path in all.SelectMany(shell => shell.Files).Concat(CommandFiles(pc).Select(file => file.Path)).Distinct())
        {
            Examine(path, file =>
            {
                if (wanted.Add(file.Path) && PlanRemoval(path, file) is { } step)
                {
                    steps.Add(step);
                }
            });
        }

        return (steps, problems.Distinct().ToList());

        void Examine(string path, Action<ShellFile> action)
        {
            try
            {
                action(ShellFile.Read(path));
            }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
            {
                problems.Add($"{path} is left alone: {e.Message.TrimEnd('.')}.");
            }
        }
    }

    private static Step? PlanWrite(AliasTarget target, ShellFile file, ShellEnvironment pc, SshHome home)
    {
        string? old = ManagedBlock.Find(file.Text);
        if (target.Syntax == EAliasSyntax.Cmd && file.Exists && old == null)
        {
            throw new IOException("it exists and is not from DCX Ops");
        }

        int? folders = old != null ? AliasText.CreatedFoldersOf(old) : file.Exists ? null : MissingFolders(file.Path).Count;
        string block = Generate(target, file, pc, home, folders);
        if (old != null && IsSame(file, old, block))
        {
            return null;
        }

        string text = ManagedBlock.Put(file.Text, file.Encode(block), NewLine(target.Syntax, file, pc));
        EAliasChange action = old != null ? EAliasChange.ReplaceBlock : file.Exists ? EAliasChange.AddBlock : EAliasChange.CreateFile;
        return new Step(new AliasFileChange(target.Path, LinkTarget(target.Path, file), action, block, old == null ? null : file.Decode(old)), file, text, folders);
    }

    private static Step? PlanRemoval(string path, ShellFile file)
    {
        if (ManagedBlock.Find(file.Text) is not { } old)
        {
            return null;
        }

        string text = ManagedBlock.Remove(file.Text);
        int? folders = AliasText.CreatedFoldersOf(old);
        EAliasChange action = folders != null && text.Length == 0 ? EAliasChange.DeleteFile : EAliasChange.RemoveBlock;
        return new Step(new AliasFileChange(path, LinkTarget(path, file), action, file.Decode(old), null), file, text, folders);
    }

    private void Write(Step step)
    {
        string path = step.File.Path;
        switch (step.Change.Action)
        {
            case EAliasChange.CreateFile:
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var stream = new FileStream(path, FileMode.CreateNew))
                {
                    stream.Write(step.File.Encoding.GetBytes(step.NewText));
                }

                break;
            case EAliasChange.DeleteFile:
                File.Delete(path);
                string? folder = Path.GetDirectoryName(path);
                for (int i = 0; i < step.CreatedFolders && folder != null && !Directory.EnumerateFileSystemEntries(folder).Any(); i++)
                {
                    Directory.Delete(folder);
                    folder = Path.GetDirectoryName(folder);
                }

                break;
            default:
                BackUp(step);
                step.File.Write(step.NewText);
                break;
        }
    }

    /// <summary>Once per file: how it was before DCX Ops touched it. Private, whatever the rights of the original are.</summary>
    private void BackUp(Step step)
    {
        string backup = Path.Combine(BackupDir, step.File.Path.Trim('/').Replace('/', '_').Replace('\\', '_').Replace(':', '_'));
        if (step.Change.Action == EAliasChange.AddBlock && !File.Exists(backup))
        {
            Directory.CreateDirectory(BackupDir);
            SshFiles.Write(backup, step.File.Bytes, isPrivate: true);
        }
    }

    private static void Try(Step step, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw ApiException.Conflict($"{step.File.Path} cannot be changed: {e.Message}");
        }
    }

    private static string Generate(AliasTarget target, ShellFile file, ShellEnvironment pc, SshHome home, int? createdFolders)
    {
        // Git Bash and its ssh understand C:/…; a backslash would need care everywhere.
        string config = target.Syntax switch
        {
            EAliasSyntax.Sh when pc.IsWindows => home.ConfigFile.Replace('\\', '/'),
            EAliasSyntax.Cmd => AliasText.CmdPath(home.ConfigFile, pc.Home),
            _ => home.ConfigFile,
        };
        return AliasText.Generate(target.Syntax, target.Aliases, config, File.Exists(home.ConfigFile), createdFolders, NewLine(target.Syntax, file, pc));
    }

    private static string NewLine(EAliasSyntax syntax, ShellFile file, ShellEnvironment pc) =>
        ManagedBlock.NewLineOf(file.Text, syntax == EAliasSyntax.Cmd || (syntax == EAliasSyntax.PowerShell && pc.IsWindows) ? "\r\n" : "\n");

    private static bool IsSame(ShellFile file, string block, string expected) => AliasText.CommandsOf(file.Decode(block)).SequenceEqual(AliasText.CommandsOf(expected));

    private static string? LinkTarget(string path, ShellFile file) => file.Path == path ? null : file.Path;

    private static List<string> MissingFolders(string path)
    {
        List<string> missing = [];
        for (string? folder = Path.GetDirectoryName(path); folder != null && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
        {
            missing.Add(folder);
        }

        return missing;
    }

    private static List<Found> CommandFiles(ShellEnvironment pc) => pc.CommandDir == null || !Directory.Exists(pc.CommandDir)
        ? []
        : FindBlocks(Directory.GetFiles(pc.CommandDir, "*.cmd").Where(AliasConflicts.HasBlock))
            .Select(file => file with { Names = [Path.GetFileNameWithoutExtension(file.Path)] }).ToList();

    private static bool IsCommandFile(Found file) => file.Path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);

    private static bool IsForSsh(Found file) => file.Text?.Contains("@ssh ") == true;

    private static IEnumerable<Found> FindBlocks(IEnumerable<string> files)
    {
        foreach (string path in files)
        {
            Found? found = null;
            try
            {
                ShellFile file = ShellFile.Read(path);
                if (ManagedBlock.Find(file.Text) is { } block)
                {
                    found = new Found(path, file, block, AliasText.NamesIn(block), null);
                }
            }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
            {
                found = new Found(path, null, null, [], $"{path}: {e.Message.TrimEnd('.')}. Correct the file by hand.");
            }

            if (found != null)
            {
                yield return found;
            }
        }
    }

    private static string? ReloadCommand(ShellSetup shell) => shell.CommandDir != null ? null : shell.Syntax switch
    {
        EAliasSyntax.PowerShell => $". '{shell.Files[0].Replace("'", "''")}'",
        _ => $"source {Shell.Quote(shell.Files[0])}",
    };
}
