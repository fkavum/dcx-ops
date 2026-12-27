using System.Diagnostics;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Main.Core.Config;
using Main.Features.S3;

namespace Main.Features.Status;

/// <summary>Lists one key below the prefix: endpoint, login and bucket in one read-only request. The test in the settings also writes.</summary>
public static class S3Probe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(6);

    public static async Task<StatusResult> CheckAsync(S3Config? s3, CancellationToken cancellationToken)
    {
        if (S3Storage.StatusOf(s3).Problem is { } problem)
        {
            return new StatusResult(EStatusState.NotConfigured, char.ToUpperInvariant(problem[0]) + problem[1..]);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        var watch = Stopwatch.StartNew();
        try
        {
            using AmazonS3Client client = S3Storage.NewClient(s3!, retries: 0);
            await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = s3!.Bucket, Prefix = S3Storage.NormalizePrefix(s3.Prefix), MaxKeys = 1 }, timeout.Token);
            return new StatusResult(EStatusState.Online, "Keys accepted, bucket found.", watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new StatusResult(EStatusState.Offline, $"No answer within {Timeout.TotalSeconds:0} seconds.");
        }
        catch (AmazonS3Exception e) when (e.StatusCode != 0)
        {
            return Classify(e.ErrorCode, (int)e.StatusCode, e.Message, s3!.Bucket, watch.ElapsedMilliseconds);
        }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or UriFormatException or ArgumentException)
        {
            return new StatusResult(EStatusState.Offline, (e.InnerException ?? e).Message);
        }
    }

    /// <summary>The server answered with an error.</summary>
    public static StatusResult Classify(string? code, int status, string message, string bucket, long latencyMs) => status >= 500
        ? new StatusResult(EStatusState.Offline, $"The server answers {status}: {message}", latencyMs)
        : new StatusResult(EStatusState.Degraded, code switch
        {
            "InvalidAccessKeyId" => "The server answers, but does not know the access key.",
            "SignatureDoesNotMatch" => "The server answers, but the secret key does not belong to the access key.",
            "NoSuchBucket" => $"Keys accepted, but there is no bucket \"{bucket}\".",
            "AccessDenied" => $"The server answers, but the access key may not list the bucket \"{bucket}\".",
            _ => $"The server answers {status}: {message}",
        }, latencyMs);
}
