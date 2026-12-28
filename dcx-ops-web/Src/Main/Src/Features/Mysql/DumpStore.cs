using System.Text.Json;
using Main.Core.Common;

namespace Main.Features.Mysql;

/// <summary>
/// The dumps on this PC: below .data/dumps, named by <see cref="MysqlNames.DumpName"/>, with the details in "&lt;dump&gt;.json" next to it. The files are the
/// only record, so one that is copied into the folder shows up, and one that is deleted by hand is gone.
/// </summary>
public sealed class DumpStore(AppPaths paths)
{
    private const string DetailsExtension = ".json";

    private readonly HashSet<string> _given = [];

    public string Root { get; } = Path.Combine(paths.DataDir, "dumps");

    public IReadOnlyList<LocalDump> List()
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }

        return new DirectoryInfo(Root).EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(file => MysqlNames.IsDump(file.Name))
            .Select(file => Describe(file, Path.GetRelativePath(Root, file.FullName).Replace('\\', '/')))
            .OrderByDescending(dump => dump.TakenAt)
            .ToList();
    }

    public LocalDump? Find(string file) => new FileInfo(PathOf(file)) is { Exists: true } info ? Describe(info, file) : null;

    public LocalDump Get(string file) => Find(file) ?? throw ApiException.NotFound($"There is no dump {file} on this PC.");

    /// <summary>The path of a dump name from outside. Never leaves the dumps folder and never names another kind of file.</summary>
    public string PathOf(string file)
    {
        bool valid = MysqlNames.IsDump(file) && !file.Contains('\\') && !file.Contains(':')
                     && !file.Any(char.IsControl) && file.Split('/').All(part => part is not ("" or "." or ".."));
        return valid ? Path.Combine([Root, ..file.Split('/')]) : throw ApiException.BadRequest($"Not the name of a dump: {file}");
    }

    public string DetailsPathOf(string file) => PathOf(file) + DetailsExtension;

    public static string DetailsNameOf(string file) => file + DetailsExtension;

    /// <summary>
    /// A name that is not taken yet, also when two dumps start in the same second. Those given out before count too: such a file may be in the bucket only,
    /// and would be overwritten there.
    /// </summary>
    public string NewName(string server, string database, string environment, DateTime time)
    {
        string name = MysqlNames.DumpName(server, database, environment, time);
        string stem = name[..^".sql.gz".Length];
        lock (_given)
        {
            for (int i = 2; File.Exists(PathOf(name)) || _given.Contains(name); i++)
            {
                name = $"{stem}_{i}.sql.gz";
            }

            _given.Add(name);
        }

        return name;
    }

    public void SaveDetails(string file, DumpDetails details) =>
        File.WriteAllText(DetailsPathOf(file), JsonSerializer.Serialize(details, AppJson.Indented));

    /// <summary>Null when it is something else.</summary>
    public static DumpDetails? ParseDetails(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<DumpDetails>(text, AppJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Delete(string file)
    {
        Get(file);
        File.Delete(PathOf(file));
        File.Delete(DetailsPathOf(file));
    }

    private LocalDump Describe(FileInfo info, string file)
    {
        DumpDetails? details = null;
        try
        {
            string path = info.FullName + DetailsExtension;
            details = File.Exists(path) ? ParseDetails(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The dump is what counts.
        }

        return new LocalDump(file, details?.Database ?? MysqlNames.DatabaseOf(file), info.Length, details?.TakenAt ?? info.LastWriteTimeUtc, details);
    }
}
