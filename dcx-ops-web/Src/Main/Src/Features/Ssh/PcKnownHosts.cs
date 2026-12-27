using System.Net;
using System.Net.Sockets;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh;

/// <summary>
/// What this PC's own known_hosts says about the keys a server shows, so that the user need not compare them himself. Only read.
/// </summary>
/// <param name="Keys">For each shown key.</param>
/// <param name="KnownAs">The name or address under which the file has the server; null when it does not, or the name there is hashed.</param>
public sealed record PcKnownHosts(EKnownByPc Verdict, string? KnownAs, IReadOnlyDictionary<PublicKey, EKnownByPc> Keys)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public static async Task<PcKnownHosts> CompareAsync(IProcessRunner runner, string file, HostConfig host, IReadOnlyList<PublicKey> shown)
    {
        if (!File.Exists(file))
        {
            return Unknown();
        }

        // The first place the file has a key for decides: an address may have belonged to another server before.
        foreach (string place in new[] { HostKeys.NameOf(host) }.Concat((await FindAddressesAsync(host.Address!)).Select(address => HostKeys.NameOf(address, host.Port))))
        {
            // ssh-keygen also finds hashed names, patterns and lists.
            CapturedResult found = await runner.CaptureAsync(new ProcessSpec("ssh-keygen", "-F", place, "-f", file), Timeout);
            IReadOnlyList<PublicKey> known = HostKeys.ParseAll(found.StdOut);
            if (known.Count > 0)
            {
                return Compare(shown, known, place);
            }
        }

        // The same key under another name is the same server: nobody else can use it.
        List<(string Host, PublicKey Key)> elsewhere = HostKeys.Lines(await File.ReadAllTextAsync(file)).Where(line => shown.Contains(line.Key)).ToList();
        return elsewhere.Count == 0 ? Unknown() : Compare(shown, elsewhere.Select(line => line.Key).ToList(), elsewhere.Select(line => line.Host).FirstOrDefault(name => name[0] != '|'));

        PcKnownHosts Unknown() => new(EKnownByPc.Unknown, null, shown.ToDictionary(key => key, _ => EKnownByPc.Unknown));
    }

    private static PcKnownHosts Compare(IReadOnlyList<PublicKey> shown, IReadOnlyList<PublicKey> known, string? knownAs)
    {
        Dictionary<PublicKey, EKnownByPc> keys = shown.ToDictionary(key => key, key =>
            known.Contains(key) ? EKnownByPc.Same : known.Any(other => other.Type == key.Type) ? EKnownByPc.Different : EKnownByPc.Unknown);
        // Not one that fits is as bad as one that differs.
        bool isSame = keys.ContainsValue(EKnownByPc.Same) && !keys.ContainsValue(EKnownByPc.Different);
        return new PcKnownHosts(isSame ? EKnownByPc.Same : EKnownByPc.Different, knownAs, keys);
    }

    private static async Task<IReadOnlyList<string>> FindAddressesAsync(string address)
    {
        if (IPAddress.TryParse(address, out _))
        {
            return [];
        }

        try
        {
            return (await Dns.GetHostAddressesAsync(address).WaitAsync(TimeSpan.FromSeconds(3))).Select(ip => ip.ToString()).ToList();
        }
        catch (Exception e) when (e is SocketException or TimeoutException or ArgumentException)
        {
            return [];
        }
    }
}
