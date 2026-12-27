using System.Collections.Concurrent;
using System.Diagnostics;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh;

/// <summary>Trust, install and test of the servers, and the state of it all.</summary>
public sealed class SshSetupService(
    IConfigStore configStore, SshFolder folder, IProcessRunner runner, IToolResolver tools, ISshCommandBuilder commands, AppPaths paths)
{
    private static readonly TimeSpan LocalTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Longer than ssh's own ConnectTimeout, so that its message is seen.</summary>
    private static readonly TimeSpan RemoteTimeout = TimeSpan.FromSeconds(30);

    /// <summary>What the user was shown last, per host: exactly that is written when he confirms.</summary>
    private readonly ConcurrentDictionary<string, (string KnownAs, IReadOnlyList<PublicKey> Keys)> _scans = new();

    public SshStatus GetStatus()
    {
        AppConfig config = configStore.Config;
        SshHome home;
        try
        {
            home = SshHome.Of(config);
        }
        catch (ApiException e)
        {
            return new SshStatus(config.Ssh.Dir, e.Message, [], false, [], [], DescribeDcx(null));
        }

        List<StoredKey> stored = home.KeyNames().Select(name => SshFolder.FindKey(home, name)).OfType<StoredKey>().ToList();
        string? defaultKey = home.DefaultKey;
        List<SshKeyInfo> keys = stored.Select(key => new SshKeyInfo(
            key.Name, home.KeyFile(key.Name), key.Text, key.Key.Type, key.Key.Fingerprint, key.Name == defaultKey, SshKeyService.UsersOf(config, home, key.Name))).ToList();
        string knownHosts = SshFolder.ReadOrEmpty(home.KnownHostsFile);
        List<SshHostStatus> hosts = config.Hosts.Where(host => host.Kind != EHostKind.Local).Select(Describe).ToList();
        return new SshStatus(home.Dir, null, keys, SshFolder.IsConfigCurrent(config, home), SshFiles.FindExposed(home), hosts, DescribeDcx(home));

        SshHostStatus Describe(HostConfig host)
        {
            bool git = host.Kind == EHostKind.Git;
            string? keyName = home.KeyOf(host);
            StoredKey? key = stored.FirstOrDefault(key => key.Name == keyName);
            if (SshHosts.FindProblem(config, host) is { } problem)
            {
                return new SshHostStatus(host.Name, host.Alias, git, null, host.Description, problem, keyName, key != null, [], null, null);
            }

            string? script = git || key == null ? null : InstallScript.For(key.Key, SshKeyService.Comment);
            return new SshHostStatus(
                host.Name, host.Alias, git, $"{host.User}@{host.Address}{(host.Port == 22 ? "" : $":{host.Port}")}", host.Description, null, keyName, key != null,
                HostKeys.Find(knownHosts, HostKeys.NameOf(host)).Select(known => new HostKeyInfo(known.Type, known.Fingerprint)).ToList(),
                script, script == null || OperatingSystem.IsWindows() ? null : InstallScript.FromThisPc(host, home, script));
        }
    }

    /// <summary>Asks the host for its keys. Nothing is trusted yet.</summary>
    public async Task<HostScan> ScanAsync(string hostName)
    {
        HostConfig host = configStore.Config.RequireSshHost(hostName);
        SshHome home = SshHome.Of(configStore.Config);
        CapturedResult result = await runner.CaptureAsync(
            new ProcessSpec("ssh-keyscan", "-T", "8", "-p", host.Port.ToString(), "-t", "ed25519,ecdsa,rsa", host.Address!), RemoteTimeout);
        List<PublicKey> keys = HostKeys.ParseAll(result.StdOut).Distinct().ToList();
        if (keys.Count == 0)
        {
            string? reason = result.StdErr.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0 && line[0] != '#');
            throw new ApiException(StatusCodes.Status502BadGateway, $"{host.Address} port {host.Port} did not answer with a host key{(reason == null ? "." : $": {reason}")}");
        }

        string knownAs = HostKeys.NameOf(host);
        _scans[hostName] = (knownAs, keys);

        // Read only, and only as a hint: a key this PC has used before is most likely the right one.
        string pcFile = AppPaths.Expand("~/.ssh/known_hosts");
        IReadOnlyList<PublicKey> pcKeys = File.Exists(pcFile)
            ? HostKeys.ParseAll((await runner.CaptureAsync(new ProcessSpec("ssh-keygen", "-F", knownAs, "-f", pcFile), LocalTimeout)).StdOut)
            : [];

        IReadOnlyList<PublicKey> trusted = HostKeys.Find(SshFolder.ReadOrEmpty(home.KnownHostsFile), knownAs);
        return new HostScan(hostName, keys.Select(Describe).ToList(), trusted.Any(key => !keys.Contains(key)));

        ScannedKey Describe(PublicKey key) => new(key.Type, key.Fingerprint,
            pcKeys.Contains(key) ? EKnownByPc.Same : pcKeys.Any(known => known.Type == key.Type) ? EKnownByPc.Different : EKnownByPc.Unknown);
    }

    /// <summary>Writes the keys of the last scan to the app's known_hosts, when they are the ones the user has seen.</summary>
    public Task TrustAsync(string hostName, IReadOnlyList<string> fingerprints) => folder.ChangeAsync(home =>
    {
        HostConfig host = configStore.Config.RequireSshHost(hostName);
        if (!_scans.TryGetValue(hostName, out (string KnownAs, IReadOnlyList<PublicKey> Keys) scan)
            || scan.KnownAs != HostKeys.NameOf(host)
            || !scan.Keys.Select(key => key.Fingerprint).ToHashSet().SetEquals(fingerprints))
        {
            throw ApiException.Conflict("These are not the keys of the last check. Check the host key again.");
        }

        SshFiles.Write(home.KnownHostsFile, HostKeys.Replace(SshFolder.ReadOrEmpty(home.KnownHostsFile), scan.KnownAs, scan.Keys));
        _scans.TryRemove(hostName, out _);
        return Task.CompletedTask;
    });

    /// <summary>Installs the public key on the server, logging in once with this PC's own ssh setup.</summary>
    public async Task<SshResult> InstallKeyAsync(string hostName)
    {
        HostConfig host = configStore.Config.RequireSshHost(hostName);
        if (host.Kind == EHostKind.Git)
        {
            throw ApiException.BadRequest("Add the public key in the account settings of the git server.");
        }

        await folder.WriteConfigAsync();
        SshHome home = SshHome.Of(configStore.Config);
        PublicKey key = RequireKey(home, host).Key;

        // GlobalKnownHostsFile: accept what was trusted in the app, without writing to ~/.ssh/known_hosts.
        string knownHosts = OperatingSystem.IsWindows() ? home.KnownHostsFile.Replace('\\', '/') : home.KnownHostsFile;
        List<string> args =
        [
            "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", $"GlobalKnownHostsFile=\"{knownHosts}\"",
            "-o", "UpdateHostKeys=no", "-o", "ClearAllForwardings=yes", "-o", "ControlPath=none", "-o", "ConnectTimeout=10",
            ..await FindPcDestinationAsync(host), InstallScript.For(key, SshKeyService.Comment),
        ];
        SshResult result = await RunAsync(new ProcessSpec("ssh", args), code => code == 0);
        return result.Ok ? result : result with { Hint = "This PC's own ssh could not log in and install it. Use one of the commands below instead." };
    }

    /// <summary>Logs in with the host's key and runs a harmless command.</summary>
    public async Task<SshResult> TestAsync(string hostName)
    {
        HostConfig host = configStore.Config.RequireSshHost(hostName);
        await folder.WriteConfigAsync();
        SshHome home = SshHome.Of(configStore.Config);
        RequireKey(home, host);
        // A git server has no shell: it greets and closes, GitHub with exit code 1. 255 is ssh's own failure.
        return host.Kind == EHostKind.Git
            ? await RunAsync(new ProcessSpec("ssh", "-F", home.ConfigFile, "-o", "BatchMode=yes", "-T", host.Alias), code => code is >= 0 and not 255)
            : await RunAsync(commands.BuildCommand(hostName, "hostname; uname -sr"), code => code == 0);
    }

    private async Task<SshResult> RunAsync(ProcessSpec spec, Func<int, bool> isOk)
    {
        tools.Require(spec.Program);
        var watch = Stopwatch.StartNew();
        CapturedResult result = await runner.CaptureAsync(spec, RemoteTimeout);
        string output = (result.StdOut + result.StdErr).Trim();
        bool ok = !result.TimedOut && isOk(result.ExitCode);
        return new SshResult(ok, spec.Display, result.TimedOut ? $"{output}\nNo answer within {RemoteTimeout.TotalSeconds} seconds.".Trim() : output,
            result.ExitCode, watch.ElapsedMilliseconds, ok ? null : Explain(output));
    }

    private static string? Explain(string output) => output switch
    {
        _ when output.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED") => "The host answers with another key than the trusted one. Check the host key, and find out why it changed before trusting it.",
        _ when output.Contains("Host key verification failed") => "The host key is not trusted yet. Use \"Trust host key\" first.",
        _ when output.Contains("Permission denied") => "The host does not accept the key. Install the public key there, and check the user in the config.",
        _ when output.Contains("Could not resolve") => "The address in the config is not known. Check it, and the network.",
        _ when output.Contains("connect to host") => "The host is not reachable. Check address, port and network.",
        _ => null,
    };

    /// <summary>
    /// The PC's ssh config may have the login (key, jump host) under the same alias; then use that, otherwise the plain address.
    /// </summary>
    private async Task<IReadOnlyList<string>> FindPcDestinationAsync(HostConfig host)
    {
        CapturedResult result = await runner.CaptureAsync(new ProcessSpec("ssh", "-G", host.Alias), LocalTimeout);
        HashSet<string> lines = result.StdOut.Split('\n').Select(line => line.Trim().ToLowerInvariant()).ToHashSet();
        bool same = lines.Contains($"hostname {host.Address!.ToLowerInvariant()}") && lines.Contains($"port {host.Port}") && lines.Contains($"user {host.User!.ToLowerInvariant()}");
        return same ? [host.Alias] : ["-p", host.Port.ToString(), "-l", host.User!, host.Address!];
    }

    private static StoredKey RequireKey(SshHome home, HostConfig host) => home.KeyOf(host) is not { } name
        ? throw ApiException.Conflict("The app has no ssh key yet. Add one first.")
        : SshFolder.FindKey(home, name) ?? throw ApiException.Conflict($"Host \"{host.Name}\" uses the key \"{name}\", which does not exist. Choose another one.");

    private DcxInfo DescribeDcx(SshHome? home)
    {
        bool windows = OperatingSystem.IsWindows();
        string path = Path.Combine(paths.RepoRoot, "dcx-ops-manager", "tools", windows ? "dcx.cmd" : "dcx");
        string configFile = (home?.ConfigFile ?? "").Replace('\\', '/');
        return new DcxInfo(path, windows, home == null || home.Dir == SshHome.DefaultDir ? null : home.Dir, $"ssh -F {Shell.Quote(configFile)}");
    }
}
