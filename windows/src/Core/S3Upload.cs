using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace FiveDIIIRemote.Core;

/// <summary>Amazon S3 and compatible services.</summary>
sealed class S3Upload(S3Settings settings, string secret) : IUploadClient
{
    public async Task<string> Test(CancellationToken stop)
    {
        await Run(s3 => s3.HeadBucketAsync(new HeadBucketRequest { BucketName = settings.Bucket }, stop));
        return $"Connected to bucket {settings.Bucket}.";
    }

    public Task Upload(string file, CancellationToken stop) => Run(s3 => s3.PutObjectAsync(new PutObjectRequest
    {
        BucketName = settings.Bucket,
        Key = UploadSettings.RemoteName(settings.Prefix, file),
        FilePath = file,
    }, stop));

    async Task Run(Func<AmazonS3Client, Task> action)
    {
        string? region = null;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var client = Connect(region);
                await action(client);
                return;
            }
            // The bucket lives in another region: ask again there.
            catch (AmazonS3Exception e) when (attempt == 0 && settings.EndpointUrl.Length == 0
                && BucketRegion(e) is { Length: > 0 } actual) { region = actual; }
            catch (AmazonS3Exception e) { throw new UploadException(Explain(e), e); }
            catch (AmazonClientException e) { throw new UploadException(
                settings.AccessKeyId.Length == 0 ? "no access key entered, and no usable AWS profile on this PC" : e.Message, e); }
            catch (HttpRequestException e) { throw new UploadException("could not reach the server", e); }
        }
    }

    static string? BucketRegion(AmazonS3Exception e) =>
        (e.InnerException as Amazon.Runtime.Internal.HttpErrorResponseException)?.Response?.GetHeaderValue("x-amz-bucket-region");

    static string Explain(AmazonS3Exception e) => e.ErrorCode switch
    {
        "InvalidAccessKeyId" => "the access key ID is not valid",
        "SignatureDoesNotMatch" => "the secret access key is wrong",
        "NoSuchBucket" => "bucket not found",
        _ => e.StatusCode switch
        {
            HttpStatusCode.NotFound => "bucket not found",
            HttpStatusCode.Forbidden => "access denied: check the keys and the bucket's permissions",
            _ => e.Message,
        },
    };

    AmazonS3Client Connect(string? region)
    {
        var config = new AmazonS3Config { Timeout = TimeSpan.FromMinutes(10), MaxErrorRetry = 2 };
        if (settings.EndpointUrl.Length > 0)
        {
            config.ServiceURL = settings.EndpointUrl;
            config.ForcePathStyle = true;
            config.AuthenticationRegion = settings.Region.Length > 0 ? settings.Region : "us-east-1";
            // Many compatible services do not know Amazon's newer checksums.
            config.RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED;
            config.ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED;
        }
        else
        {
            var name = region ?? (settings.Region.Length > 0 ? settings.Region : null);
            config.RegionEndpoint = name is null
                ? FallbackRegionFactory.GetRegionEndpoint() ?? RegionEndpoint.USEast1
                : RegionEndpoint.GetBySystemName(name);
        }
        if (settings.AccessKeyId.Length == 0) return new(config);  // the PC's AWS profile
        if (secret.Length == 0) throw new UploadException("enter the secret access key");
        return new(new BasicAWSCredentials(settings.AccessKeyId, secret), config);
    }
}
