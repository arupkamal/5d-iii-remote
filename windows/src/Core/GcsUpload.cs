using System.Net;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Cloud.Storage.V1;

namespace FiveDIIIRemote.Core;

/// <summary>Google Cloud Storage, with a service account key file or the PC's own sign-in.</summary>
sealed class GcsUpload(GcsSettings settings) : IUploadClient
{
    public async Task<string> Test(CancellationToken stop)
    {
        await Run(async client =>
        {
            await foreach (var _ in client.ListObjectsAsync(settings.Bucket, options: new() { PageSize = 1 }).WithCancellation(stop)) break;
        });
        return $"Connected to bucket {settings.Bucket}.";
    }

    public Task Upload(string file, CancellationToken stop) => Run(async client =>
    {
        await using var stream = File.OpenRead(file);
        await client.UploadObjectAsync(settings.Bucket, UploadSettings.RemoteName(settings.Prefix, file),
            "application/octet-stream", stream, cancellationToken: stop);
    });

    async Task Run(Func<StorageClient, Task> action)
    {
        try
        {
            using var client = await Connect();
            await action(client);
        }
        catch (GoogleApiException e)
        {
            throw new UploadException(e.HttpStatusCode switch
            {
                HttpStatusCode.NotFound => "bucket not found",
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "access denied: check the key file and the bucket's permissions",
                _ => e.Error?.Message ?? "Google refused the request",
            }, e);
        }
        catch (TokenResponseException e) { throw new UploadException($"Google sign-in failed: {e.Error?.ErrorDescription ?? e.Error?.Error}", e); }
        catch (HttpRequestException e) { throw new UploadException("could not reach the server", e); }
    }

    async Task<StorageClient> Connect()
    {
        // For tests with a local server.
        if (Environment.GetEnvironmentVariable("STORAGE_TEST_SERVER") is { Length: > 0 } server)
            return await new StorageClientBuilder { BaseUri = $"{server.TrimEnd('/')}/storage/v1/", UnauthenticatedAccess = true }.BuildAsync();
        return await new StorageClientBuilder { GoogleCredential = await Credential() }.BuildAsync();
    }

    async Task<GoogleCredential> Credential()
    {
        if (settings.CredentialsFile.Length == 0)
        {
            try { return await GoogleCredential.GetApplicationDefaultAsync(); }
            catch (InvalidOperationException e)
            {
                throw new UploadException("choose a service account key file, or run: gcloud auth application-default login", e);
            }
        }
        try
        {
            return (await CredentialFactory.FromFileAsync<ServiceAccountCredential>(settings.CredentialsFile, CancellationToken.None)).ToGoogleCredential();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new UploadException("cannot read the key file", e); }
        catch (Exception e) when (e is not UploadException) { throw new UploadException("the key file is not a Google service account key", e); }
    }
}
