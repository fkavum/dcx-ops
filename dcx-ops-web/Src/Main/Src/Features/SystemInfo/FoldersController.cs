using Main.Core.Common;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.SystemInfo;

/// <param name="Parent">Null at the top.</param>
/// <param name="Folders">Names of the folders in it, without hidden ones.</param>
public sealed record FolderListing(string Path, string? Parent, IReadOnlyList<string> Folders);

/// <summary>For the folder picker: a browser does not tell a page the path of a folder that was chosen in its own dialog.</summary>
[ApiController]
[Route("api/system/folders")]
public sealed class FoldersController : ControllerBase
{
    /// <param name="path">Empty: the home folder.</param>
    [HttpGet]
    public FolderListing Get(string? path)
    {
        string full = AppPaths.Expand(string.IsNullOrWhiteSpace(path) ? "~" : path.Trim(), "~");
        var folder = new DirectoryInfo(full);
        if (!folder.Exists)
        {
            throw ApiException.NotFound($"There is no folder {full}");
        }

        try
        {
            List<string> names = folder.EnumerateDirectories()
                .Where(item => !item.Name.StartsWith('.') && (item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .Select(item => item.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
            return new FolderListing(full, folder.Parent?.FullName, names);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, $"{full} cannot be read: {e.Message}");
        }
    }
}
