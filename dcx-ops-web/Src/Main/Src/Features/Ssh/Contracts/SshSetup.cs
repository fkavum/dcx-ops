using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Ssh.Contracts;

// Answers and requests of /api/ssh. Twin: dcx-ops-client/src/features/ssh/api.ts

/// <param name="Error">The ssh folder cannot be used; everything else is empty then.</param>
/// <param name="ConfigUpToDate">The ssh config file matches the hosts in the app config.</param>
/// <param name="Exposed">Files that other users of this PC can access.</param>
public sealed record SshStatus(
    string Dir, string? Error, IReadOnlyList<SshKeyInfo> Keys, bool ConfigUpToDate, IReadOnlyList<string> Exposed, IReadOnlyList<SshHostStatus> Hosts,
    DcxInfo Dcx);

/// <param name="Name">Also the name of its file.</param>
/// <param name="IsDefault">Used by every host that does not choose a key.</param>
/// <param name="UsedBy">Names of the hosts that log in with it, chosen or by default.</param>
public sealed record SshKeyInfo(string Name, string Path, string PublicKey, string Type, string Fingerprint, bool IsDefault, IReadOnlyList<string> UsedBy);

/// <param name="Problem">Why the host cannot be used, from the config; null when it can.</param>
/// <param name="Key">The key it uses, chosen or default; null when there is none at all.</param>
/// <param name="HasKey">That key exists.</param>
/// <param name="TrustedKeys">What the app's known_hosts holds for it.</param>
/// <param name="InstallOnServer">Command that installs the key when run on the server; null without a key.</param>
/// <param name="InstallFromThisPc">The same from a terminal here, with the server's password. Not offered on Windows.</param>
public sealed record SshHostStatus(
    string Name, string Alias, bool Git, string? Target, string? Label, string? Description, string? Problem, string? Key, bool HasKey,
    IReadOnlyList<HostKeyInfo> TrustedKeys, string? InstallOnServer, string? InstallFromThisPc);

public sealed record HostKeyInfo(string Type, string Fingerprint);

/// <param name="CustomDir">Set when the ssh folder is not the default, which the dcx command then has to be told.</param>
public sealed record DcxInfo(string Path, bool Windows, string? CustomDir, string GitSshCommand);

public enum EKnownByPc
{
    /// <summary>This PC's own known_hosts has the same key.</summary>
    Same,

    /// <summary>This PC's own known_hosts has another key of this type for the host.</summary>
    Different,
    Unknown,
}

public sealed record ScannedKey(string Type, string Fingerprint, EKnownByPc KnownByPc);

/// <param name="Changed">The app trusts the host already, with other keys.</param>
/// <param name="Trusted">The app trusts the host already, and nothing has changed.</param>
/// <param name="Verdict">What this PC's own known_hosts says about the server as a whole.</param>
/// <param name="KnownAs">The name or address it has there, when it can be told.</param>
public sealed record HostScan(string HostName, IReadOnlyList<ScannedKey> Keys, bool Changed, bool Trusted, EKnownByPc Verdict, string? KnownAs);

/// <param name="Hint">What it means and what to do about it, when known.</param>
public sealed record SshResult(bool Ok, string Command, string Output, int ExitCode, long Milliseconds, string? Hint, EProblem? Problem = null);

public sealed record KeyNameRequest(string? Name);

/// <summary>A key pair, as text or as files on this PC. The public part may be left out: it follows from the private one.</summary>
public sealed record AddKeyRequest(string? Name, string? PrivateKey, string? PrivatePath, string? PublicKey, string? PublicPath);

/// <param name="IncludePrivate">Otherwise only the public key.</param>
/// <param name="Overwrite">Without it, existing files are an error (409).</param>
public sealed record ExportKeyRequest(string? Folder, bool IncludePrivate, bool Overwrite);

public sealed record ExportKeyResult(IReadOnlyList<string> Files);

/// <summary>A host of the app config. Empty fields are left out of the file and mean the default.</summary>
/// <param name="Notify">Null: stays as it is stored. To switch it off, send one that is not enabled.</param>
public sealed record HostForm(
    string? Name, EHostKind Kind, string? SshAlias, string? Address, int Port, string? User, string? Key, string? ProjectsRoot, string? Description, NotifyConfig? Notify = null,
    string? Label = null);

/// <param name="Label">Empty: none.</param>
public sealed record HostLabelRequest(string? Label);

public sealed record TrustRequest(IReadOnlyList<string> Fingerprints);
