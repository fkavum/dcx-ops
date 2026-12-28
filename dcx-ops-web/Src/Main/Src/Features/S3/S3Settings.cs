using System.Net;
using System.Text.Json.Nodes;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.S3;

public enum ECheckState
{
    Ok,
    Failed,

    /// <summary>Not tried, because an earlier step failed.</summary>
    Skipped,
}

public sealed record S3Check(string Name, ECheckState State, string? Message);

public sealed record S3TestResult(bool Ok, IReadOnlyList<S3Check> Checks);

/// <summary>The "s3" section as the page sends it. A secret that comes back masked, or not at all, means the stored one.</summary>
/// <param name="Notify">Null: stays as it is stored. To switch it off, send one that is not enabled.</param>
public sealed record S3Form(
    string? Endpoint, string? Region, string? Bucket, string? AccessKey, string? SecretKey, string? Prefix, bool ForcePathStyle = true, NotifyConfig? Notify = null);

/// <summary>Changes and tries the "s3" section.</summary>
public sealed class S3Settings(IConfigStore configStore, S3Storage storage)
{
    private static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(15);

    public S3Status Save(S3Form sent)
    {
        configStore.Update(text =>
        {
            JsonObject section = ConfigText.GetSection(text, "s3") as JsonObject ?? new JsonObject();
            ConfigText.Merge(section, Complete(sent));
            return ConfigText.SetSection(text, "s3", section);
        });
        return storage.Status;
    }

    /// <summary>One step after the other with the values of the form, which need not be saved.</summary>
    public async Task<S3TestResult> TestAsync(S3Form sent, CancellationToken cancellationToken)
    {
        S3Config s3 = Complete(sent);
        if (S3Storage.StatusOf(s3).Problem is { } problem)
        {
            throw ApiException.BadRequest($"Nothing to test yet: {problem}");
        }

        // Each step proves something the one before does not. The order matters: the first failure is the reason for the rest.
        string[] names = ["Server answers", "Keys accepted", "Bucket exists", "Can list", "Can write", "Can read", "Can delete"];
        int step = 0;
        List<S3Check> checks = [];
        string prefix = S3Storage.NormalizePrefix(s3.Prefix);
        string key = $"{prefix}tmp/dcx-ops-connection-test-{Guid.NewGuid():N}";
        string where = prefix.Length == 0 ? "in the whole bucket" : $"under {prefix}";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AnswerTime);
        bool written = false;
        AmazonS3Client? client = null;
        try
        {
            client = S3Storage.NewClient(s3, retries: 0);
            ListObjectsV2Response list = await client.ListObjectsV2Async(
                new ListObjectsV2Request { BucketName = s3.Bucket, Prefix = prefix, MaxKeys = 1 }, timeout.Token);
            Pass(null);
            Pass(null);
            Pass(s3.Bucket);
            Pass($"{where}{(list.KeyCount > 0 ? "" : ", nothing there yet")}");

            await client.PutObjectAsync(new PutObjectRequest { BucketName = s3.Bucket, Key = key, ContentBody = "DCX Ops connection test" }, timeout.Token);
            written = true;
            Pass(where);
            using (await client.GetObjectAsync(s3.Bucket, key, timeout.Token))
            {
                Pass(null);
            }

            await client.DeleteObjectAsync(s3.Bucket, key, timeout.Token);
            written = false;
            Pass(null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Fail($"No answer within {AnswerTime.TotalSeconds:0} seconds.");
        }
        catch (AmazonS3Exception e) when (e.StatusCode != 0)
        {
            // The server did answer, so its error code tells how far the first request came.
            if (step == 0)
            {
                Pass(null);
                if (IsAboutTheBucket(e))
                {
                    Pass(null);
                }
                else if (e.ErrorCode == "AccessDenied")
                {
                    Pass(null);
                    checks.Add(new S3Check(names[step++], ECheckState.Skipped, "the server does not say"));
                }
            }

            Fail(Explain(e, s3));
        }
        catch (System.Xml.XmlException)
        {
            Pass(null);
            Fail("Something answers at this endpoint, but it is not S3 storage. Is it the address of the web console instead?");
        }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or UriFormatException or ArgumentException)
        {
            Fail((e.InnerException ?? e).Message);
        }
        finally
        {
            if (written)
            {
                // Best effort: the failure that is reported is the earlier one.
                await Task.WhenAny(client!.DeleteObjectAsync(s3.Bucket, key, CancellationToken.None), Task.Delay(5000, CancellationToken.None));
            }

            client?.Dispose();
        }

        bool ok = checks.All(check => check.State == ECheckState.Ok);
        checks.AddRange(names.Skip(step).Select(name => new S3Check(name, ECheckState.Skipped, null)));
        return new S3TestResult(ok, checks);

        void Pass(string? message) => checks.Add(new S3Check(names[step++], ECheckState.Ok, message));
        void Fail(string message) => checks.Add(new S3Check(names[step++], ECheckState.Failed, message));
    }

    private static bool IsAboutTheBucket(AmazonS3Exception e) =>
        e.ErrorCode is "NoSuchBucket" or "InvalidBucketName" or "PermanentRedirect" or "AuthorizationHeaderMalformed" || e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MovedPermanently;

    private static string Explain(AmazonS3Exception e, S3Config s3) => e.ErrorCode switch
    {
        "InvalidAccessKeyId" => "The server does not know this access key.",
        "SignatureDoesNotMatch" => "The secret key does not belong to this access key.",
        "NoSuchBucket" => $"There is no bucket \"{s3.Bucket}\". Create it on the server first.",
        "AccessDenied" => "The server refuses it: this access key has no permission for that.",
        "PermanentRedirect" or "AuthorizationHeaderMalformed" => $"The bucket is in another region: {e.Message}",
        _ => $"{(string.IsNullOrEmpty(e.ErrorCode) ? $"HTTP {(int)e.StatusCode}" : e.ErrorCode)}: {e.Message}",
    };

    private S3Config Complete(S3Form sent)
    {
        S3Config? stored = configStore.Config.S3;
        string endpoint = (sent.Endpoint ?? "").Trim().TrimEnd('/');
        if (endpoint.Length > 0 && !(Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https"))
        {
            throw ApiException.BadRequest($"The endpoint must start with https:// or http:// (it is \"{endpoint}\").");
        }

        return new S3Config
        {
            Endpoint = endpoint,
            Region = string.IsNullOrWhiteSpace(sent.Region) ? new S3Config().Region : sent.Region.Trim(),
            Bucket = (sent.Bucket ?? "").Trim(),
            AccessKey = SecretMask.Restore(sent.AccessKey, stored?.AccessKey),
            SecretKey = SecretMask.Restore(sent.SecretKey, stored?.SecretKey),
            Prefix = (sent.Prefix ?? "").Trim(),
            ForcePathStyle = sent.ForcePathStyle,
            Notify = sent.Notify == null ? stored?.Notify : NotifyConfig.Clean(sent.Notify),
        };
    }
}
