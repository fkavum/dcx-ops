namespace Main.Core.Common;

/// <summary>
/// Why something cannot be reached or used, in the order in which it has to be solved. The client has a next step and an explanation
/// for each: features/status/problems.ts.
/// </summary>
public enum EProblem
{
    // ---- the way to a host

    /// <summary>The host is not in the config, or address, user or port are missing.</summary>
    HostConfig,

    /// <summary>Nothing answers there.</summary>
    HostOffline,

    /// <summary>The app has no key or no ssh config for it yet.</summary>
    SshNotSetUp,
    HostNotTrusted,
    HostKeyChanged,

    /// <summary>The host does not have the app's public key.</summary>
    KeyRefused,

    /// <summary>ssh failed in another way.</summary>
    SshFailed,

    // ---- the database there

    /// <summary>The target is incomplete in the config.</summary>
    TargetConfig,

    /// <summary>A program is missing.</summary>
    Program,

    /// <summary>Docker is not running, or may not be used.</summary>
    Docker,

    /// <summary>Stopped, or not there.</summary>
    Container,

    /// <summary>No MySQL answers.</summary>
    Server,
    Login,

    /// <summary>The server and the login work, but the database is not there.</summary>
    Database,
}
