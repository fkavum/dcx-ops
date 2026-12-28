using System.Text.Json;

namespace Main.Core.Common;

/// <summary>Small state of the app in the data folder: one JSON file, replaced as a whole, readable by the user only.</summary>
public static class DataFile
{
    /// <summary>Null when it is not there. One that cannot be read is put aside: losing state is better than an app that does not start.</summary>
    public static T? Read<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), AppJson.Options) : null;
        }
        catch (JsonException)
        {
            File.Move(path, path + ".broken", overwrite: true);
            return null;
        }
    }

    public static void Write(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        string part = path + ".part";
        using (var stream = new FileStream(part, options))
        {
            JsonSerializer.Serialize(stream, value, value.GetType(), AppJson.Indented);
        }

        File.Move(part, path, overwrite: true);
    }
}
