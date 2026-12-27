using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh;

/// <summary>The app's named keys: create, take in, rename, delete, copy out.</summary>
public sealed partial class SshKeyService(SshFolder folder, IConfigStore configStore, IProcessRunner runner)
{
    private const int MaxLength = 64 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [GeneratedRegex("[^A-Za-z0-9._-]")]
    private static partial Regex NotForComment();

    /// <summary>Tells in authorized_keys where a key comes from.</summary>
    public static string Comment => "dcx-ops@" + NotForComment().Replace(Environment.MachineName, "-");

    public Task GenerateAsync(string? name) => AddAsync(name, async fresh =>
    {
        CapturedResult result = await runner.CaptureAsync(
            new ProcessSpec("ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-C", Comment, "-f", fresh), Timeout);
        if (!result.Succeeded)
        {
            throw new ApiException(StatusCodes.Status500InternalServerError, $"ssh-keygen failed: {result.StdErr.Trim()}");
        }
    });

    /// <summary>Copies a pair into the app's folder; files it comes from are only read.</summary>
    public async Task ImportAsync(AddKeyRequest request)
    {
        string privateText = await ReadAsync(request.PrivateKey, request.PrivatePath, "private key")
                             ?? throw ApiException.BadRequest("The private key is missing: paste it, choose its file or enter the path.");
        string? publicText = await ReadAsync(request.PublicKey, request.PublicPath, "public key");
        CheckPrivate(privateText);
        PublicKey? given = null;
        if (publicText != null)
        {
            publicText = publicText.Split('\n').Select(line => line.Trim()).First(line => line.Length > 0);
            given = PublicKey.Parse(publicText) ?? throw ApiException.BadRequest("The public key is not one line like \"ssh-ed25519 AAAA… name\".");
        }

        await AddAsync(request.Name, async fresh =>
        {
            SshFiles.Write(fresh, privateText);
            CapturedResult result = await runner.CaptureAsync(new ProcessSpec("ssh-keygen", "-y", "-P", "", "-f", fresh), Timeout);
            if (!result.Succeeded || PublicKey.Parse(result.StdOut) is not { } derived)
            {
                throw ApiException.BadRequest(result.StdErr.Contains("passphrase")
                    ? "The private key has a passphrase. The app runs ssh in the background, where nobody can type it, so it can only use a key without one. Make a copy and remove it there: ssh-keygen -p -f <copy>"
                    : $"ssh-keygen cannot read the private key: {result.StdErr.Replace(fresh, "the key").Trim()}");
            }

            if (given != null && given != derived)
            {
                throw ApiException.BadRequest(
                    $"The two keys do not belong together. The private key's public part is {derived.Type} {derived.Fingerprint}, the given one is {given.Type} {given.Fingerprint}.");
            }

            // The comment behind the data is the user's own when there is one.
            string line = publicText ?? result.StdOut.Trim();
            string comment = string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(2));
            SshFiles.Write(fresh + ".pub", $"{derived.Type} {derived.Data} {(comment.Length > 0 ? comment : Comment)}\n");
        });
    }

    /// <summary>The key stays the same one, so servers that know it need nothing. Hosts that use it follow.</summary>
    public Task RenameAsync(string name, string? newName) => folder.ChangeAsync(home =>
    {
        SshFolder.RequireKey(home, name);
        newName = newName?.Trim();
        if (newName == name)
        {
            return Task.CompletedTask;
        }

        bool sameFile = string.Equals(newName, name, StringComparison.OrdinalIgnoreCase); // only its capitals change
        RequireFreeName(home, newName, sameFile);
        bool wasDefault = home.DefaultKey == name;
        MovePair(home.KeyFile(name), home.KeyFile(newName!));
        try
        {
            configStore.Update(text =>
            {
                text = ConfigText.ReplaceValues(text, "key", name, newName!, "hosts");
                return wasDefault && configStore.Current.Status == EConfigStatus.Ok ? WithDefault(text, newName) : text;
            });
        }
        catch
        {
            MovePair(home.KeyFile(newName!), home.KeyFile(name));
            throw;
        }

        return Task.CompletedTask;
    });

    public Task SetDefaultAsync(string name) => folder.ChangeAsync(home =>
    {
        SshFolder.RequireKey(home, name);
        configStore.Update(text => WithDefault(text, name));
        return Task.CompletedTask;
    });

    public Task DeleteAsync(string name) => folder.ChangeAsync(home =>
    {
        SshFolder.RequireKey(home, name);
        List<string> users = UsersOf(configStore.Config, home, name);
        if (users.Count > 0)
        {
            throw ApiException.Conflict(
                $"The key \"{name}\" is used by {string.Join(", ", users)}. Give {(users.Count == 1 ? "it" : "them")} another key first{(home.DefaultKey == name ? ", or make another key the default" : "")}.");
        }

        if (home.ConfiguredDefault == name)
        {
            configStore.Update(text => WithDefault(text, null));
        }

        File.Delete(home.KeyFile(name));
        File.Delete(home.PublicKeyFile(name));
        return Task.CompletedTask;
    });

    /// <summary>Copies the files, byte for byte, to a folder of the user's choice.</summary>
    public ExportKeyResult Export(string name, ExportKeyRequest request)
    {
        SshHome home = SshHome.Of(configStore.Config);
        SshFolder.RequireKey(home, name);
        if (string.IsNullOrWhiteSpace(request.Folder))
        {
            throw ApiException.BadRequest("Choose the folder to copy to.");
        }

        string target = Path.TrimEndingDirectorySeparator(AppPaths.Expand(request.Folder.Trim(), "~"));
        if (!Directory.Exists(target))
        {
            throw ApiException.BadRequest($"There is no folder {target}");
        }

        if (string.Equals(target, home.Dir, StringComparison.OrdinalIgnoreCase))
        {
            throw ApiException.BadRequest("That is the app's own ssh folder. Choose another one.");
        }

        List<(string From, string To, bool IsPrivate)> files = [(home.PublicKeyFile(name), Path.Combine(target, name + ".pub"), false)];
        if (request.IncludePrivate)
        {
            files.Add((home.KeyFile(name), Path.Combine(target, name), true));
        }

        List<string> existing = files.Select(file => file.To).Where(Path.Exists).ToList();
        if (existing.Count > 0 && !request.Overwrite)
        {
            throw ApiException.Conflict($"Already there: {string.Join(", ", existing)}");
        }

        try
        {
            foreach ((string from, string to, bool isPrivate) in files)
            {
                SshFiles.Write(to, File.ReadAllBytes(from), isPrivate);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw ApiException.BadRequest($"Cannot write to {target}: {e.Message}");
        }

        return new ExportKeyResult(files.Select(file => file.To).ToList());
    }

    /// <summary>Names of the hosts that log in with this key, chosen or by default.</summary>
    public static List<string> UsersOf(AppConfig config, SshHome home, string name) =>
        config.Hosts.Where(host => host.Kind != EHostKind.Local && home.KeyOf(host) == name).Select(host => host.Name).ToList();

    /// <param name="create">Writes the pair to the given path and the same with ".pub".</param>
    private Task AddAsync(string? name, Func<string, Task> create) => folder.ChangeAsync(async home =>
    {
        name = name?.Trim();
        RequireFreeName(home, name);
        string? defaultBefore = home.DefaultKey;
        string fresh = Path.Combine(home.Dir, $".new-{Guid.NewGuid():N}");
        try
        {
            await create(fresh);
            MovePair(fresh, home.KeyFile(name!));
            SshFiles.ProtectFile(home.KeyFile(name!));
            SshFiles.ProtectFile(home.PublicKeyFile(name!));
        }
        finally
        {
            File.Delete(fresh);
            File.Delete(fresh + ".pub");
        }

        // Written down, so that a further key never changes what the hosts use. Without a config file there are no hosts yet,
        // and it is not up to a key to create one.
        if (string.IsNullOrEmpty(home.ConfiguredDefault) && configStore.Current.Status == EConfigStatus.Ok)
        {
            configStore.Update(text => WithDefault(text, defaultBefore ?? name));
        }
    });

    private static void RequireFreeName(SshHome home, string? name, bool sameFile = false)
    {
        if (SshKeyName.FindProblem(name) is { } problem)
        {
            throw ApiException.BadRequest(problem);
        }

        // Not File.Exists: on some file systems "Mini" and "mini" are one file, on others two.
        if (!sameFile && Directory.GetFiles(home.Dir).Select(Path.GetFileName)
                .Any(file => name!.Equals(file, StringComparison.OrdinalIgnoreCase) || $"{name}.pub".Equals(file, StringComparison.OrdinalIgnoreCase)))
        {
            throw ApiException.Conflict($"There is already a key \"{name}\". Choose another name.");
        }
    }

    private static void MovePair(string from, string to)
    {
        File.Move(from, to);
        File.Move(from + ".pub", to + ".pub");
    }

    private static string WithDefault(string text, string? name)
    {
        JsonObject section = ConfigText.GetSection(text, "ssh") as JsonObject ?? new JsonObject();
        if (name == null)
        {
            section.Remove("defaultKey");
        }
        else
        {
            section["defaultKey"] = name;
        }

        return ConfigText.SetSection(text, "ssh", section);
    }

    private static async Task<string?> ReadAsync(string? text, string? path, string what)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            var file = new FileInfo(AppPaths.Expand(path.Trim(), "~"));
            if (!file.Exists)
            {
                throw ApiException.BadRequest($"There is no file {file.FullName}");
            }

            try
            {
                text = file.Length > MaxLength ? "" : await File.ReadAllTextAsync(file.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw ApiException.BadRequest($"{file.FullName} cannot be read: {e.Message}");
            }
        }

        // It may have come by way of Windows, or lost its last line break when it was copied.
        text = text.Length > MaxLength ? "" : text.Trim().ReplaceLineEndings("\n") + "\n";
        return text.Length > 1 ? text : throw ApiException.BadRequest($"This is not a {what}.");
    }

    private static void CheckPrivate(string text)
    {
        if (text.StartsWith("-----BEGIN ") && text.Contains("PRIVATE KEY-----"))
        {
            return;
        }

        throw ApiException.BadRequest(
            text.StartsWith("PuTTY-User-Key-File") ? "This is a PuTTY key (.ppk). Convert it first: in PuTTYgen, Conversions, Export OpenSSH key."
            : PublicKey.Parse(text) != null ? "This is the public key. The private one is the file without .pub."
            : "This is not a private key: it should begin with \"-----BEGIN … PRIVATE KEY-----\".");
    }
}
