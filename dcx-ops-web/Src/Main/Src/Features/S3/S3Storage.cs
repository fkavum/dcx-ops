using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.S3;

/// <param name="Problem">Why it cannot be used; null when it can (which does not mean that the server answers).</param>
public sealed record S3Status(bool Configured, string? Problem, string? Endpoint, string? Bucket, string? Prefix);

/// <param name="Name">The key without the configured prefix.</param>
public sealed record S3File(string Name, long Size, DateTime ModifiedAt);

/// <summary>
/// The configured bucket, seen as files below the configured prefix; nothing outside the prefix can be reached. The bucket is shared: a
/// feature keeps to a folder of its own (dumps: "mysql/"). The config is read per call, so a changed file needs no restart.
/// </summary>
public sealed class S3Storage(IConfigStore configStore)
{
    private const string ShaKey = "sha256";
    private const long PartSize = 16 * 1024 * 1024; // up to 10 000 parts: 160 GB
    private static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(20);

    public S3Status Status => StatusOf(configStore.Config.S3);

    public static S3Status StatusOf(S3Config? s3)
    {
        if (s3 == null)
        {
            return new S3Status(false, "not set up yet.", null, null, null);
        }

        string?[] required = [s3.Bucket, s3.AccessKey, s3.SecretKey];
        string? problem = required.Any(string.IsNullOrWhiteSpace) ? "bucket, access key or secret key is empty."
            : required.Append(s3.Endpoint).Any(value => value!.Contains(ConfigValidator.Placeholder))
                ? $"there are still {ConfigValidator.Placeholder} values."
                : null;
        return new S3Status(problem == null, problem, s3.Endpoint, s3.Bucket, NormalizePrefix(s3.Prefix));
    }

    /// <summary>The object key of a name: "backups" and "/backups/" both give "backups/name".</summary>
    public static string KeyOf(string prefix, string name)
    {
        if (name.Length == 0 || name.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw ApiException.BadRequest($"Not a valid name: {name}");
        }

        return NormalizePrefix(prefix) + name;
    }

    /// <summary>In parts when the file is big. Checks afterwards that the stored object has the full size.</summary>
    public Task UploadAsync(string file, string name, string? sha256, Action<long> progress, CancellationToken cancellationToken) =>
        UseAsync(async (client, s3) =>
        {
            string key = KeyOf(s3.Prefix, name);
            var request = new TransferUtilityUploadRequest { BucketName = s3.Bucket, Key = key, FilePath = file, PartSize = PartSize };
            if (sha256 != null)
            {
                request.Metadata[ShaKey] = sha256;
            }

            request.UploadProgressEvent += (_, args) => progress(args.TransferredBytes);
            using var transfer = new TransferUtility(client);
            await transfer.UploadAsync(request, cancellationToken);

            GetObjectMetadataResponse stored = await client.GetObjectMetadataAsync(s3.Bucket, key, cancellationToken);
            long size = new FileInfo(file).Length;
            if (stored.ContentLength != size)
            {
                throw new InvalidOperationException($"The bucket holds {stored.ContentLength} bytes of {name}, the file has {size}.");
            }

            return true;
        });

    /// <summary>The checksum given at the upload; null when the object was stored by something else.</summary>
    public Task<(long Size, string? Sha256)> DescribeAsync(string name, CancellationToken cancellationToken) =>
        UseAsync(async (client, s3) =>
        {
            GetObjectMetadataResponse stored = await client.GetObjectMetadataAsync(s3.Bucket, KeyOf(s3.Prefix, name), cancellationToken);
            return (stored.ContentLength, (string?)stored.Metadata[ShaKey]);
        });

    /// <summary>Writes to exactly this path; the caller moves it into place when it is complete.</summary>
    public Task DownloadAsync(string name, string file, Action<long> progress, CancellationToken cancellationToken) =>
        UseAsync(async (client, s3) =>
        {
            using GetObjectResponse response = await client.GetObjectAsync(s3.Bucket, KeyOf(s3.Prefix, name), cancellationToken);
            await using FileStream target = File.Create(file);
            byte[] buffer = new byte[128 * 1024];
            long total = 0;
            int count;
            while ((count = await response.ResponseStream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                progress(total += count);
            }

            if (total != response.ContentLength)
            {
                throw new InvalidOperationException($"The download of {name} ended after {total} of {response.ContentLength} bytes.");
            }

            return true;
        });

    /// <summary>A small text object.</summary>
    public Task<string> ReadTextAsync(string name, int maxLength, CancellationToken cancellationToken) =>
        UseAsync(async (client, s3) =>
        {
            using GetObjectResponse response = await client.GetObjectAsync(s3.Bucket, KeyOf(s3.Prefix, name), cancellationToken);
            if (response.ContentLength > maxLength)
            {
                throw new InvalidOperationException($"{name} is too large to be read: {response.ContentLength} bytes.");
            }

            using var reader = new StreamReader(response.ResponseStream);
            return await reader.ReadToEndAsync(cancellationToken);
        });

    /// <param name="folder">With a "/" at the end; nothing else is asked for. The names in the answer begin with it.</param>
    public Task<IReadOnlyList<S3File>> ListAsync(string folder, CancellationToken cancellationToken) =>
        UseAsync(async (client, s3) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(AnswerTime);
            string prefix = NormalizePrefix(s3.Prefix);
            var request = new ListObjectsV2Request { BucketName = s3.Bucket, Prefix = prefix + folder };
            List<S3File> files = [];
            ListObjectsV2Response response;
            do
            {
                try
                {
                    response = await client.ListObjectsV2Async(request, timeout.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new ApiException(StatusCodes.Status504GatewayTimeout, $"No answer from {s3.Endpoint} within {AnswerTime.TotalSeconds:0} seconds.");
                }

                files.AddRange((response.S3Objects ?? []).Where(item => !item.Key.EndsWith('/'))
                    .Select(item => new S3File(item.Key[prefix.Length..], item.Size ?? 0, (item.LastModified ?? default).ToUniversalTime())));
                request.ContinuationToken = response.NextContinuationToken;
            }
            while (response.IsTruncated == true);

            return (IReadOnlyList<S3File>)files;
        });

    /// <summary>No error when it does not exist: S3 itself does not tell.</summary>
    public Task DeleteAsync(string name, CancellationToken cancellationToken) =>
        UseAsync(async (client, s3) => await client.DeleteObjectAsync(s3.Bucket, KeyOf(s3.Prefix, name), cancellationToken));

    internal static string NormalizePrefix(string? prefix)
    {
        string trimmed = (prefix ?? "").Trim('/');
        return trimmed.Length == 0 ? "" : trimmed + "/";
    }

    internal static AmazonS3Client NewClient(S3Config s3, int retries)
    {
        var settings = new AmazonS3Config
        {
            AuthenticationRegion = s3.Region,
            ForcePathStyle = s3.ForcePathStyle,
            MaxErrorRetry = retries,
            // The checksum headers the SDK adds by default are refused by some S3-compatible servers.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        if (string.IsNullOrWhiteSpace(s3.Endpoint))
        {
            settings.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(s3.Region); // Amazon itself
        }
        else
        {
            settings.ServiceURL = s3.Endpoint;
        }

        return new AmazonS3Client(new BasicAWSCredentials(s3.AccessKey, s3.SecretKey), settings);
    }

    private async Task<T> UseAsync<T>(Func<AmazonS3Client, S3Config, Task<T>> action)
    {
        S3Status status = Status;
        if (!status.Configured)
        {
            throw ApiException.Conflict($"S3 is not set up: {status.Problem}");
        }

        S3Config s3 = configStore.Config.S3!;
        using AmazonS3Client client = NewClient(s3, retries: 2);
        try
        {
            return await action(client, s3);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound && e.ErrorCode != "NoSuchBucket")
        {
            throw ApiException.NotFound("There is no such file in the bucket.");
        }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException)
        {
            throw new ApiException(StatusCodes.Status502BadGateway, $"S3 ({s3.Endpoint}, bucket {s3.Bucket}): {e.Message}");
        }
    }
}
