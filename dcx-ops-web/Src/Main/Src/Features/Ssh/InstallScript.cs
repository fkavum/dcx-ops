using Main.Core.Config;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh;

/// <summary>Adds the app's public key to authorized_keys of the user it runs as; running it again changes nothing.</summary>
public static class InstallScript
{
    /// <summary>Plain sh, wrapped so that it also works from a fish or csh login shell.</summary>
    /// <param name="comment">Shown at the end of the line in authorized_keys. Letters, digits and "@._-" only.</param>
    public static string For(PublicKey key, string comment)
    {
        const string file = "~/.ssh/authorized_keys";
        // A last line without a newline would otherwise swallow the key.
        string script = $"umask 077; mkdir -p ~/.ssh && touch {file} && "
                        + $"if grep -qF {key.Data} {file}; then echo \"key was already installed\"; "
                        + $"else [ -z \"$(tail -c 1 {file})\" ] || echo >> {file}; "
                        + $"echo \"{key.Type} {key.Data} {comment}\" >> {file} && echo \"key installed\"; fi";
        return $"sh -c {Shell.Quote(script)}";
    }

    /// <summary>For a terminal on this PC: logs in with the server's password, through the app's own config.</summary>
    public static string FromThisPc(HostConfig host, SshHome home, string installScript) =>
        $"ssh -F {Shell.Quote(home.ConfigFile)} -o PubkeyAuthentication=no {host.Alias} {Shell.Quote(installScript)}";
}
