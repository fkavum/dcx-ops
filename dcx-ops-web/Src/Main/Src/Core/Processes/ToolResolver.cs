using System.Collections.Concurrent;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Core.Processes;

public sealed class ToolResolver(IConfigStore configStore, IEnumerable<ToolDefinition> definitions, IServiceProvider services) : IToolResolver
{
    // Last registration wins, so a feature may redefine a tool.
    private readonly Dictionary<string, ToolDefinition> _definitions =
        definitions.GroupBy(tool => tool.Name).ToDictionary(group => group.Key, group => group.Last());

    private readonly ConcurrentDictionary<string, string?> _versions = new();

    public string? Find(string name)
    {
        if (configStore.Config.Tools.TryGetValue(name, out string? configured) && !string.IsNullOrEmpty(configured))
        {
            string path = AppPaths.Expand(configured, ConfigPaths.LocalRoot(configStore.Config));
            return File.Exists(path) ? path : null;
        }

        IEnumerable<string> dirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // On Windows a bash in System32 is WSL's: another file system and another docker. Only Git Bash will do.
        if (OperatingSystem.IsWindows() && name == "bash")
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            dirs = dirs.Where(dir => !dir.StartsWith(windows, StringComparison.OrdinalIgnoreCase)
                                     && !dir.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase));
        }

        if (_definitions.TryGetValue(name, out ToolDefinition? definition))
        {
            dirs = dirs.Concat(definition.ExtraDirs.SelectMany(ExpandDir));
        }

        string[] fileNames = OperatingSystem.IsWindows() && !Path.HasExtension(name) ? [name + ".exe", name + ".cmd", name + ".bat"] : [name];
        return dirs.SelectMany(dir => fileNames.Select(file => Path.Combine(dir, file))).FirstOrDefault(IsExecutable);
    }

    public string Require(string name) => Find(name) ?? throw new ToolMissingException(name, _definitions.GetValueOrDefault(name)?.InstallHint);

    public async Task<IReadOnlyList<ToolInfo>> DescribeAllAsync(CancellationToken cancellationToken = default)
    {
        return await Task.WhenAll(_definitions.Values.Select(async tool =>
        {
            string? path = Find(tool.Name);
            string? version = path == null || tool.VersionArgs.Length == 0 ? null : await GetVersionAsync(tool, path, cancellationToken);
            return new ToolInfo(tool.Name, path != null, path, version, tool.Purpose, tool.InstallHint);
        }));
    }

    private async Task<string?> GetVersionAsync(ToolDefinition tool, string path, CancellationToken cancellationToken)
    {
        if (_versions.TryGetValue(path, out string? known))
        {
            return known;
        }

        string? version = null;
        try
        {
            // The runner itself needs this resolver, hence not a constructor argument.
            CapturedResult result = await services.GetRequiredService<IProcessRunner>()
                .CaptureAsync(new ProcessSpec(path, tool.VersionArgs), TimeSpan.FromSeconds(5), cancellationToken);
            // ssh -V prints to stderr
            version = (result.StdOut + "\n" + result.StdErr).Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Found but does not start: the empty version shows it.
        }

        return _versions[path] = version;
    }

    /// <summary>Resolves "~" and "*" segments; folders that do not exist are dropped.</summary>
    private static IEnumerable<string> ExpandDir(string dir)
    {
        // A Windows folder on a Mac (or the reverse) would be taken for a relative path.
        if (dir[0] != '~' && !Path.IsPathFullyQualified(dir))
        {
            return [];
        }

        if (!dir.Contains('*'))
        {
            return [dir[0] == '~' ? AppPaths.Expand(dir.Replace('\\', Path.DirectorySeparatorChar)) : dir];
        }

        string root = Path.GetPathRoot(dir)!;
        IEnumerable<string> current = [root];
        foreach (string segment in dir[root.Length..].Split('/', '\\'))
        {
            current = segment.Contains('*')
                ? current.Where(Directory.Exists).SelectMany(parent => Directory.GetDirectories(parent, segment).OrderDescending())
                : current.Select(parent => Path.Combine(parent, segment));
        }

        return current.Where(Directory.Exists).ToList();
    }

    private static bool IsExecutable(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        const UnixFileMode anyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & anyExecute) != 0;
    }
}
