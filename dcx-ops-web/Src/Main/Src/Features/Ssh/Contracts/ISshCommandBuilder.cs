using Main.Core.Processes;

namespace Main.Features.Ssh.Contracts;

/// <summary>Turns "this shell command on that host" into a program with arguments, for a job, a tail or a capture.</summary>
public interface ISshCommandBuilder
{
    /// <summary>True for this PC: an empty name, or a host of kind "local".</summary>
    bool IsLocal(string? hostName);

    /// <summary>
    /// <paramref name="shellCommand"/> is bash text and runs in bash, on this PC or over ssh with the app's own key.
    /// Values that go into it must be quoted by the caller, see <see cref="Shell"/>. Changes nothing and connects to nothing.
    /// </summary>
    /// <exception cref="Main.Core.Common.ApiException">The host is unknown, a git server, or incomplete in the config.</exception>
    ProcessSpec BuildCommand(string? hostName, string shellCommand);
}
