using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace FiveDIIIRemote.Core;

public interface ISecrets
{
    string Get(UploadDestination destination);
    void Set(UploadDestination destination, string value);
}

/// <summary>Passwords and secret keys, kept in Windows Credential Manager.</summary>
public sealed unsafe partial class WindowsSecrets(string prefix) : ISecrets
{
    const uint Generic = 1, ThisComputer = 2;
    const int NotFound = 1168;

    string? Target(UploadDestination destination) => destination switch
    {
        UploadDestination.S3 => $"{prefix}/s3_secret_access_key",
        UploadDestination.Ftp => $"{prefix}/ftp_password",
        _ => null,
    };

    public string Get(UploadDestination destination)
    {
        if (Target(destination) is not { } target || !CredReadW(target, Generic, 0, out var credential)) return "";
        try { return Encoding.UTF8.GetString(credential->Blob, (int)credential->BlobSize); }
        finally { CredFree(credential); }
    }

    public void Set(UploadDestination destination, string value)
    {
        if (Target(destination) is not { } target) return;
        if (value.Length == 0)
        {
            if (!CredDeleteW(target, Generic, 0) && Marshal.GetLastPInvokeError() is var error and not NotFound)
                throw new Win32Exception(error);
            return;
        }
        var blob = Encoding.UTF8.GetBytes(value);
        fixed (char* name = target, user = "5D III Remote")
        fixed (byte* bytes = blob)
        {
            var credential = new Credential
            {
                Type = Generic, Persist = ThisComputer, TargetName = name, UserName = user,
                Blob = bytes, BlobSize = (uint)blob.Length,
            };
            if (!CredWriteW(&credential, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Credential
    {
        public uint Flags, Type;
        public char* TargetName, Comment;
        public long LastWritten;
        public uint BlobSize;
        public byte* Blob;
        public uint Persist, AttributeCount;
        public void* Attributes;
        public char* TargetAlias, UserName;
    }

    [LibraryImport("advapi32", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredReadW(string target, uint type, uint flags, out Credential* credential);

    [LibraryImport("advapi32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWriteW(Credential* credential, uint flags);

    [LibraryImport("advapi32", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDeleteW(string target, uint type, uint flags);

    [LibraryImport("advapi32")] private static partial void CredFree(void* buffer);
}
