using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Ssh;

/// <summary>A key pair in the app's ssh folder.</summary>
/// <param name="Text">The line of the .pub file.</param>
public sealed record StoredKey(string Name, string Text, PublicKey Key);

/// <summary>Every change in the app's ssh folder goes through here: one at a time, with correct access rights and an up-to-date ssh config after it.</summary>
public sealed class SshFolder(IConfigStore configStore)
{
    private readonly SemaphoreSlim _writeLock = new(1);

    public async Task ChangeAsync(Func<SshHome, Task> change)
    {
        await _writeLock.WaitAsync();
        try
        {
            // An unreadable config looks like one without hosts and without ssh.dir: that must not be written anywhere.
            if (configStore.Current is { Status: EConfigStatus.Invalid } broken)
            {
                throw ApiException.Conflict($"The config file cannot be read. Correct it first: {broken.Error}");
            }

            SshHome home = SshHome.Of(configStore.Config);
            SshFiles.Protect(home);
            await change(home);

            // The change may have been one of the app config.
            AppConfig config = configStore.Config;
            home = SshHome.Of(config);
            if (!IsConfigCurrent(config, home))
            {
                SshFiles.Write(home.ConfigFile, SshConfigText.Generate(config, home));
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Writes the ssh config and corrects access rights.</summary>
    public Task WriteConfigAsync() => ChangeAsync(_ => Task.CompletedTask);

    public static bool IsConfigCurrent(AppConfig config, SshHome home) => ReadOrEmpty(home.ConfigFile) == SshConfigText.Generate(config, home);

    public static StoredKey? FindKey(SshHome home, string? name)
    {
        if (SshKeyName.FindProblem(name) != null || !File.Exists(home.KeyFile(name!)))
        {
            return null;
        }

        string text = ReadOrEmpty(home.PublicKeyFile(name!)).Trim();
        return PublicKey.Parse(text) is { } key ? new StoredKey(name!, text, key) : null;
    }

    public static StoredKey RequireKey(SshHome home, string? name) =>
        FindKey(home, name) ?? throw ApiException.NotFound($"There is no key \"{name}\" in {home.Dir}.");

    public static string ReadOrEmpty(string path) => File.Exists(path) ? File.ReadAllText(path) : "";
}
