using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace Main.Tests;

/// <summary>As much of an S3 server as the app uses, in memory. What is in it, what it lists and what it refuses is up to the test.</summary>
public sealed class FakeBucket : IDisposable
{
    private readonly HttpListener _listener;

    public FakeBucket()
    {
        for (int i = 0; ; i++)
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Endpoint = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
            }

            _listener = new HttpListener();
            _listener.Prefixes.Add(Endpoint + "/");
            try
            {
                _listener.Start();
                break;
            }
            catch (HttpListenerException) when (i < 20)
            {
                // Another test took the port meanwhile.
            }
        }

        _ = Task.Run(ServeAsync);
    }

    public sealed record Item(byte[] Content, string? Sha256, DateTime ModifiedAt);

    public string Endpoint { get; }
    public ConcurrentDictionary<string, Item> Items { get; } = new();
    public ConcurrentQueue<string> Deleted { get; } = new();

    /// <summary>Its clock.</summary>
    public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    /// <summary>"PUT mysql/…": true refuses it.</summary>
    public Func<string, bool> Refuses { get; set; } = _ => false;

    public bool ListsNothing { get; set; }

    /// <summary>What becomes of an upload.</summary>
    public Func<Item, Item> Alter { get; set; } = item => item;

    public string Config => $$"""{ "endpoint": "{{Endpoint}}", "bucket": "b", "accessKey": "access-1", "secretKey": "secret-1" }""";

    public void Put(string name, string text, DateTime? modifiedAt = null) => Items[name] = new Item(Encoding.UTF8.GetBytes(text), null, modifiedAt ?? Now());

    public void Dispose() => _listener.Close();

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            try
            {
                HttpListenerContext context = await _listener.GetContextAsync();
                _ = Task.Run(() =>
                {
                    Answer(context.Request, context.Response);
                    context.Response.Close();
                });
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    private void Answer(HttpListenerRequest request, HttpListenerResponse response)
    {
        string name = Uri.UnescapeDataString(request.Url!.AbsolutePath)["/b".Length..].TrimStart('/');
        if (Refuses($"{request.HttpMethod} {name}"))
        {
            response.StatusCode = 403;
            Write("<Error><Code>AccessDenied</Code><Message>refused by the test</Message></Error>");
            return;
        }

        switch (request.HttpMethod)
        {
            case "GET" when name.Length == 0:
                string prefix = request.QueryString["prefix"] ?? "";
                Write($"<ListBucketResult><IsTruncated>false</IsTruncated>{string.Concat(Items.Where(item => !ListsNothing && item.Key.StartsWith(prefix)).Select(item =>
                    $"<Contents><Key>{SecurityElement.Escape(item.Key)}</Key><LastModified>{item.Value.ModifiedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)}</LastModified><Size>{item.Value.Content.Length}</Size></Contents>"))}</ListBucketResult>");
                break;
            case "PUT":
                using (var body = new MemoryStream())
                {
                    request.InputStream.CopyTo(body);
                    bool isChunked = request.Headers["x-amz-content-sha256"]?.StartsWith("STREAMING-") == true;
                    Item stored = Items[name] = Alter(new Item(isChunked ? Unchunk(body.ToArray()) : body.ToArray(), request.Headers["x-amz-meta-sha256"], Now()));
                    response.Headers["ETag"] = EtagOf(stored.Content);
                }

                break;
            case "DELETE":
                Items.TryRemove(name, out _);
                Deleted.Enqueue(name);
                response.StatusCode = 204;
                break;
            case "GET" or "HEAD" when Items.TryGetValue(name, out Item? item):
                response.Headers["ETag"] = EtagOf(item.Content);
                response.Headers["Last-Modified"] = item.ModifiedAt.ToString("R");
                if (item.Sha256 != null)
                {
                    response.Headers["x-amz-meta-sha256"] = item.Sha256;
                }

                response.ContentLength64 = item.Content.Length;
                if (request.HttpMethod == "GET")
                {
                    response.OutputStream.Write(item.Content);
                }

                break;
            default:
                response.StatusCode = 404;
                break;
        }

        void Write(string xml)
        {
            response.ContentType = "application/xml";
            response.OutputStream.Write(Encoding.UTF8.GetBytes(xml));
        }
    }

    private static string EtagOf(byte[] content) => $"\"{Convert.ToHexString(MD5.HashData(content)).ToLowerInvariant()}\"";

    /// <summary>"size;chunk-signature=…", a line break, the data, a line break; the last one is empty.</summary>
    private static byte[] Unchunk(byte[] body)
    {
        using var result = new MemoryStream();
        int at = 0;
        while (at < body.Length)
        {
            int end = Array.IndexOf(body, (byte)'\n', at);
            int size = Convert.ToInt32(Encoding.ASCII.GetString(body, at, end - at).Split(';')[0].Trim(), 16);
            if (size == 0)
            {
                break;
            }

            result.Write(body, end + 1, size);
            at = end + 1 + size + 2;
        }

        return result.ToArray();
    }
}
