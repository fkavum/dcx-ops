using System.Text.Json;
using Main.Core.Common;

namespace Main.Core.Config;

public sealed class ConfigStore(AppPaths paths) : IConfigStore
{
    private const int KeptBackups = 20;

    private readonly object _lock = new();
    private (DateTime ModifiedUtc, long Length)? _stamp;
    private ConfigSnapshot? _snapshot;

    public ConfigSnapshot Current
    {
        get
        {
            lock (_lock)
            {
                var file = new FileInfo(paths.ConfigFile);
                (DateTime, long)? stamp = file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
                if (_snapshot == null || stamp != _stamp)
                {
                    _snapshot = Load(file);
                    _stamp = stamp;
                }

                return _snapshot;
            }
        }
    }

    public AppConfig Update(Func<string, string> edit, Action<AppConfig>? check = null)
    {
        lock (_lock)
        {
            // From the disk, not from the snapshot: the file may have been edited by hand a moment ago.
            var file = new FileInfo(paths.ConfigFile);
            ConfigSnapshot before = Load(file);
            if (before.Status == EConfigStatus.Invalid)
            {
                throw ApiException.Conflict($"The config file cannot be read, so it is not changed. Correct it by hand first: {before.Error}");
            }

            string text = file.Exists ? File.ReadAllText(file.FullName) : "{}\n";
            string changed = edit(text);
            AppConfig config;
            try
            {
                (config, _) = Parse(changed);
            }
            catch (Exception e) when (e is JsonException or ConfigException)
            {
                throw ApiException.BadRequest(e.Message);
            }

            check?.Invoke(config);
            if (changed != text)
            {
                Write(file, changed);
                _snapshot = null; // the new file could have the same time and size
            }

            return config;
        }
    }

    private static ConfigSnapshot Load(FileInfo file)
    {
        if (!file.Exists)
        {
            return new ConfigSnapshot(EConfigStatus.Missing, new AppConfig(), null, []);
        }

        try
        {
            (AppConfig config, IReadOnlyList<string> warnings) = Parse(File.ReadAllText(file.FullName));
            return new ConfigSnapshot(EConfigStatus.Ok, config, null, warnings);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ConfigException)
        {
            return new ConfigSnapshot(EConfigStatus.Invalid, new AppConfig(), e.Message, []);
        }
    }

    private static (AppConfig Config, IReadOnlyList<string> Warnings) Parse(string json)
    {
        AppConfig config = JsonSerializer.Deserialize<AppConfig>(json, AppJson.Options)
                           ?? throw new JsonException("The file holds no config object.");
        return (config, ConfigValidator.Validate(config, json));
    }

    /// <summary>The file is either the old one or the complete new one, never half of it. The old one goes to "backups".</summary>
    private static void Write(FileInfo file, string text)
    {
        // A link stays a link; what it points to is replaced.
        string target = (file.Exists ? file.ResolveLinkTarget(returnFinalTarget: true)?.FullName : null) ?? file.FullName;
        string dir = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(dir);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = file.Exists ? File.GetUnixFileMode(target) : UnixFileMode.UserRead | UnixFileMode.UserWrite; // it holds passwords
        }

        if (file.Exists)
        {
            Backup(target, Path.Combine(dir, "backups"));
        }

        string part = target + ".part";
        File.Delete(part);
        using (var stream = new FileStream(part, options))
        {
            using (var writer = new StreamWriter(stream, leaveOpen: true))
            {
                writer.Write(text);
            }

            stream.Flush(flushToDisk: true);
        }

        File.Move(part, target, overwrite: true);
    }

    private static void Backup(string file, string dir)
    {
        Directory.CreateDirectory(dir);
        string name = Path.GetFileNameWithoutExtension(file);
        File.Copy(file, Path.Combine(dir, $"{name}.{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"), overwrite: true);
        foreach (string old in Directory.GetFiles(dir, $"{name}.*.json").OrderDescending(StringComparer.Ordinal).Skip(KeptBackups))
        {
            File.Delete(old);
        }
    }
}
