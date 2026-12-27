using System.Security.Cryptography;
using Main.Core.Config;

namespace Main.Features.Ssh;

/// <summary>A public key as ssh writes it: type and base64 data.</summary>
public sealed record PublicKey(string Type, string Data)
{
    /// <summary>As ssh shows it: "SHA256:…".</summary>
    public string Fingerprint => "SHA256:" + Convert.ToBase64String(SHA256.HashData(Convert.FromBase64String(Data))).TrimEnd('=');

    /// <summary>Reads "type data comment"; null when it is something else.</summary>
    public static PublicKey? Parse(string text)
    {
        string[] parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && Convert.TryFromBase64String(parts[1], new byte[parts[1].Length], out int count) && count > 0
            ? new PublicKey(parts[0], parts[1])
            : null;
    }
}

/// <summary>Lines of a known_hosts file: "host type data". The app writes them unhashed, one host per line.</summary>
public static class HostKeys
{
    /// <summary>How ssh names the host in known_hosts.</summary>
    public static string NameOf(HostConfig host) => NameOf(host.Address!, host.Port);

    public static string NameOf(string address, int port) => port == 22 ? address.ToLowerInvariant() : $"[{address.ToLowerInvariant()}]:{port}";

    /// <summary>All keys in the text, whatever host they are for. Skips comments and @markers.</summary>
    public static IReadOnlyList<PublicKey> ParseAll(string text) => Lines(text).Select(line => line.Key).ToList();

    public static IReadOnlyList<PublicKey> Find(string knownHosts, string host) =>
        Lines(knownHosts).Where(line => line.Host == host).Select(line => line.Key).ToList();

    /// <summary>The text with the keys of this host replaced; everything else stays.</summary>
    public static string Replace(string knownHosts, string host, IEnumerable<PublicKey> keys)
    {
        IEnumerable<string> others = knownHosts.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Split(' ')[0] != host);
        return string.Concat(others.Concat(keys.Select(key => $"{host} {key.Type} {key.Data}")).Select(line => line + "\n"));
    }

    public static IEnumerable<(string Host, PublicKey Key)> Lines(string text)
    {
        foreach (string line in text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] is not ('#' or '@')))
        {
            string[] parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && PublicKey.Parse(parts[1]) is { } key)
            {
                yield return (parts[0], key);
            }
        }
    }
}
