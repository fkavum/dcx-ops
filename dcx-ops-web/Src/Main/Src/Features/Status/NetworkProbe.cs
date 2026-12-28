using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Main.Core.Config;

namespace Main.Features.Status;

/// <summary>A deployed endpoint from the outside: one GET, or one connection that is closed again.</summary>
public static class NetworkProbe
{
    /// <summary>Let's Encrypt certificates are renewed 30 days before the end; fewer than this means that the renewal does not work.</summary>
    public const int CertificateWarningDays = 14;

    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(4);
    public static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(6);

    /// <summary>What the server showed: a certificate problem does not end the request, so that both can be told.</summary>
    private sealed record Certificate(DateTime ExpiresUtc, string? Problem);

    public static string Describe(EndpointConfig endpoint) => endpoint.Kind == EEndpointKind.Tcp
        ? $"connect {endpoint.Address}"
        : $"GET {endpoint.Url}{(endpoint.ExpectedStatus is { } status ? $" (expects {status})" : "")}";

    public static Task<StatusResult> CheckAsync(EndpointConfig endpoint, CancellationToken cancellationToken)
    {
        string? where = endpoint.Kind == EEndpointKind.Http ? endpoint.Url : endpoint.Address;
        if (string.IsNullOrWhiteSpace(where) || where.Contains(ConfigValidator.Placeholder))
        {
            return Done(EStatusState.NotConfigured, $"The {(endpoint.Kind == EEndpointKind.Http ? "url" : "address")} is not set in the config yet.");
        }

        if (endpoint.Kind == EEndpointKind.Http)
        {
            return Uri.TryCreate(where, UriKind.Absolute, out Uri? url) && url.Scheme is "http" or "https"
                ? CheckHttpAsync(url, endpoint.ExpectedStatus, HttpTimeout, cancellationToken)
                : Done(EStatusState.NotConfigured, $"\"{where}\" is not an http or https address.");
        }

        int colon = where.LastIndexOf(':');
        return colon > 0 && int.TryParse(where[(colon + 1)..], out int port) && port is > 0 and <= 65535
            ? CheckTcpAsync(where[..colon].Trim('[', ']'), port, ConnectTimeout, cancellationToken)
            : Done(EStatusState.NotConfigured, $"\"{where}\" is not \"host:port\".");

        static Task<StatusResult> Done(EStatusState state, string message) => Task.FromResult(new StatusResult(state, message));
    }

    public static async Task<StatusResult> CheckTcpAsync(string host, int port, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        var watch = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, timeout.Token);
            return new StatusResult(EStatusState.Online, $"Port {port} is open.", watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NoAnswer(limit);
        }
        catch (SocketException e)
        {
            return new StatusResult(EStatusState.Offline, Explain(e));
        }
    }

    public static async Task<StatusResult> CheckHttpAsync(Uri url, int? expectedStatus, TimeSpan limit, CancellationToken cancellationToken)
    {
        Certificate? certificate = null;
        // A new handler each time: a kept connection would hide a server that takes no new ones, and an old certificate.
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = ConnectTimeout,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, shown, chain, errors) =>
                {
                    certificate = Read(shown, chain, errors);
                    return true; // nothing secret is sent, and the answer behind a bad certificate is worth knowing
                },
            },
        };
        using var client = new HttpClient(handler);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        var watch = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("dcx-ops-status");
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return Classify((int)response.StatusCode, response.Headers.Location, expectedStatus, certificate?.ExpiresUtc, certificate?.Problem, watch.ElapsedMilliseconds, DateTime.UtcNow);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NoAnswer(timeout.IsCancellationRequested ? limit : ConnectTimeout);
        }
        catch (HttpRequestException e)
        {
            return new StatusResult(EStatusState.Offline, e.InnerException switch
            {
                SocketException socket => Explain(socket),
                AuthenticationException tls => $"No secure connection: {tls.Message}",
                _ => e.InnerException?.Message ?? e.Message,
            });
        }
    }

    /// <summary>What an answer means. Offline is what no client can use: a bad certificate, or a proxy without its service.</summary>
    public static StatusResult Classify(
        int status, Uri? redirect, int? expectedStatus, DateTime? certificateExpiresUtc, string? certificateProblem, long latencyMs, DateTime nowUtc)
    {
        bool expected = expectedStatus == null ? status is >= 200 and < 300 : status == expectedStatus;
        int? days = certificateExpiresUtc is { } expires ? DaysLeft(expires, nowUtc) : null;
        string answer = $"Answers {status}{(redirect == null ? "" : $" to {redirect}")}{(expected ? "" : $", expected {expectedStatus?.ToString() ?? "2xx"}")}.";

        (EStatusState state, string message) = 0 switch
        {
            _ when certificateProblem != null => (EStatusState.Offline, $"{certificateProblem} Apps and browsers refuse it. {answer}"),
            _ when !expected && status >= 500 => (EStatusState.Offline, answer),
            _ when !expected => (EStatusState.Degraded, answer),
            _ when days < CertificateWarningDays => (EStatusState.Degraded, $"{answer} The certificate ends in {days} days."),
            _ => (EStatusState.Online, answer),
        };
        return new StatusResult(state, message, latencyMs)
        {
            CertificateDays = days,
            CertificateEnds = certificateExpiresUtc,
            IsWarning = state == EStatusState.Degraded && expected,
        };
    }

    /// <summary>Whole days; negative when it has ended.</summary>
    public static int DaysLeft(DateTime expiresUtc, DateTime nowUtc) => (int)Math.Floor((expiresUtc - nowUtc).TotalDays);

    public static string Explain(SocketException e) => e.SocketErrorCode switch
    {
        SocketError.ConnectionRefused => "Connection refused: the machine is there, but nothing listens on the port.",
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "The host name is not known. Check it, and the network.",
        SocketError.TimedOut => "No answer.",
        SocketError.HostUnreachable or SocketError.NetworkUnreachable => "No way to the host from here. Check the network.",
        _ => e.Message,
    };

    private static StatusResult NoAnswer(TimeSpan limit) => new(EStatusState.Offline, $"No answer within {limit.TotalSeconds:0.#} seconds.");

    private static Certificate? Read(X509Certificate? shown, X509Chain? chain, SslPolicyErrors errors)
    {
        if (shown == null)
        {
            return null;
        }

        using var certificate = new X509Certificate2(shown);
        DateTime expires = certificate.NotAfter.ToUniversalTime();
        string name = certificate.GetNameInfo(X509NameType.SimpleName, false);
        string? problem = 0 switch
        {
            _ when errors == SslPolicyErrors.None => null,
            _ when expires < DateTime.UtcNow => $"The certificate ended on {expires:yyyy-MM-dd}.",
            _ when errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) => $"The certificate is for another name ({name}).",
            _ => $"The certificate ({name}) is not trusted: {chain?.ChainStatus.FirstOrDefault().StatusInformation?.Trim()}",
        };
        return new Certificate(expires, problem);
    }
}
