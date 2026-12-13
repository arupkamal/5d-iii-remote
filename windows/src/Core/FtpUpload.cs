using System.Net.Sockets;
using System.Security.Authentication;
using FluentFTP;
using FluentFTP.Exceptions;

namespace FiveDIIIRemote.Core;

/// <summary>FTP, and FTPS with explicit TLS. The server's certificate is always verified.</summary>
sealed class FtpUpload(FtpSettings settings, string password) : IUploadClient
{
    public async Task<string> Test(CancellationToken stop)
    {
        var found = false;
        await Run(async ftp => found = settings.RemoteDir.Length == 0 || await ftp.DirectoryExists(await Folder(ftp, stop), stop), stop);
        return $"Signed in to {settings.Host}."
            + (found ? "" : " The folder is not there yet; the first upload will try to create it.");
    }

    public Task Upload(string file, CancellationToken stop) => Run(async ftp =>
    {
        var target = $"{(await Folder(ftp, stop)).TrimEnd('/')}/{Path.GetFileName(file)}";
        // NoCheck still replaces an old file; it only skips listing the folder, which some servers forbid.
        var status = await ftp.UploadFile(file, target, FtpRemoteExists.NoCheck, createRemoteDir: true, token: stop);
        if (status != FtpStatus.Success) throw new UploadException("the server did not accept the file");
    }, stop);

    /// <summary>A folder that starts with "/" counts from the server's root, others from the login folder.</summary>
    async Task<string> Folder(AsyncFtpClient ftp, CancellationToken stop)
    {
        if (settings.RemoteDir.StartsWith('/')) return settings.RemoteDir;
        var login = (await ftp.GetWorkingDirectory(stop)).TrimEnd('/');
        return $"{login}/{settings.RemoteDir.Trim('/')}";
    }

    async Task Run(Func<AsyncFtpClient, Task> action, CancellationToken stop)
    {
        var user = settings.Username.Length == 0 ? "anonymous" : settings.Username;
        await using var ftp = new AsyncFtpClient(settings.Host, user, password, settings.Port, new FtpConfig
        {
            EncryptionMode = settings.Tls ? FtpEncryptionMode.Explicit : FtpEncryptionMode.None,
            DataConnectionEncryption = true,
            ValidateAnyCertificate = false,
            ConnectTimeout = 30_000,
            ReadTimeout = 60_000,
            DataConnectionConnectTimeout = 30_000,
            DataConnectionReadTimeout = 60_000,
        });
        try
        {
            await ftp.Connect(stop);
            await action(ftp);
            await ftp.Disconnect(stop);
        }
        catch (FtpAuthenticationException e) { throw new UploadException("wrong username or password", e); }
        catch (AuthenticationException e) { throw new UploadException("the server's security certificate could not be verified", e); }
        catch (FtpSecurityNotAvailableException e) { throw new UploadException("the server does not support encrypted FTP (FTPS)", e); }
        catch (SocketException e) when (e.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData)
        {
            throw new UploadException("server not found", e);
        }
        catch (Exception e) when (e is SocketException or TimeoutException) { throw new UploadException("could not reach the server", e); }
        catch (FtpException e) { throw new UploadException((e.InnerException ?? e).Message, e); }
    }
}
