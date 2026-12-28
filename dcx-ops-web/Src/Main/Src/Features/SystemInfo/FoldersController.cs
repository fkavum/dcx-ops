using Main.Core.Common;
using Main.Core.Config;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.SystemInfo;

/// <param name="Parent">Null at the top.</param>
/// <param name="Folders">Names of the folders in it, without hidden ones.</param>
/// <param name="Files">The same for files; empty unless they were asked for.</param>
public sealed record FolderListing(string Path, string? Parent, IReadOnlyList<string> Folders, IReadOnlyList<string> Files);

/// <param name="Path">Absolute, or relative to the projects root.</param>
public sealed record NewFolderRequest(string Path);

/// <summary>For the folder picker: a browser does not tell a page the path of a folder that was chosen in its own dialog.</summary>
[ApiController]
[Route("api/system/folders")]
public sealed class FoldersController(IConfigStore configStore) : ControllerBase
{
    /// <summary>A folder with a log file per day for years is no list to choose from.</summary>
    private const int MaxFiles = 500;

    /// <param name="path">Empty: the home folder.</param>
    [HttpGet]
    public FolderListing Get(string? path, bool files)
    {
        string full = AppPaths.Expand(string.IsNullOrWhiteSpace(path) ? "~" : path.Trim(), "~");
        var folder = new DirectoryInfo(full);
        if (!folder.Exists)
        {
            throw ApiException.NotFound($"There is no folder {full}");
        }

        try
        {
            return new FolderListing(full, folder.Parent?.FullName, Names(folder.EnumerateDirectories()), files ? Names(folder.EnumerateFiles()).Take(MaxFiles).ToList() : []);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, $"{full} cannot be read: {e.Message}");
        }
    }

    /// <summary>For a project that has no folder yet. Only below the projects root: nothing else is the app's to change.</summary>
    [HttpPost]
    public FolderListing Create(NewFolderRequest request)
    {
        string root = ConfigPaths.LocalRoot(configStore.Config);
        if (string.IsNullOrWhiteSpace(configStore.Config.ProjectsRoot) || !Directory.Exists(root))
        {
            throw ApiException.Conflict("Set the projects root first: new folders are made below it.");
        }

        string full = AppPaths.Expand(request.Path.Trim(), root);
        string relative = Path.GetRelativePath(root, full);
        if (relative == "." || relative.Split('/', '\\')[0] == ".." || Path.IsPathRooted(relative))
        {
            throw ApiException.BadRequest($"{full} is not below the projects root {root}");
        }

        if (System.IO.File.Exists(full))
        {
            throw ApiException.Conflict($"{full} is a file");
        }

        Directory.CreateDirectory(full);
        return Get(full, false);
    }

    private static List<string> Names(IEnumerable<FileSystemInfo> items) => items
        .Where(item => !item.Name.StartsWith('.') && (item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
        .Select(item => item.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
}
