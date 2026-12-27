using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh;

public sealed class SshCommandBuilder(IConfigStore configStore) : ISshCommandBuilder
{
    /// <summary>A command over ssh gets a minimal PATH, without Homebrew's folders; the process runner adds the same two here.</summary>
    private const string RemotePath = "PATH=\"$PATH:/opt/homebrew/bin:/usr/local/bin\"";

    public bool IsLocal(string? hostName) => configStore.Config.IsLocalHost(hostName);

    public ProcessSpec BuildCommand(string? hostName, string shellCommand)
    {
        AppConfig config = configStore.Config;
        if (config.IsLocalHost(hostName))
        {
            return new ProcessSpec("bash", "-c", shellCommand);
        }

        HostConfig host = config.RequireSshHost(hostName!);
        if (host.Kind == EHostKind.Git)
        {
            throw ApiException.BadRequest($"\"{host.Name}\" is a git server; commands cannot run there.");
        }

        // ssh itself would only say "Can't open user config file", or "Permission denied" without a key.
        SshHome home = SshHome.Of(config);
        string? key = home.KeyOf(host);
        if (!File.Exists(home.ConfigFile) || key == null)
        {
            throw NotSetUp("The app's own ssh is not set up yet. Add a key and set up the host on General / Hosts / SSH.");
        }

        if (!File.Exists(home.KeyFile(key)))
        {
            throw NotSetUp($"Host \"{host.Name}\" uses the key \"{key}\", which does not exist. Choose another one on General / Hosts / SSH.");
        }

        // ssh hands its last argument to the login shell of the remote user, which may be zsh or fish: hence bash explicitly.
        return new ProcessSpec("ssh", "-F", home.ConfigFile, "-o", "BatchMode=yes", host.Alias, $"{RemotePath} bash -c {Shell.Quote(shellCommand)}");

        static ApiException NotSetUp(string message) => new(StatusCodes.Status409Conflict, message) { Problem = EProblem.SshNotSetUp };
    }
}
