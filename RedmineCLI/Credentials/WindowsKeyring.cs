using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace RedmineCLI.Credentials;

/// <summary>
/// Windows 資格情報マネージャー (汎用資格情報)
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsKeyring : IApiKeyStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public string? Get(ApiKeyId id)
    {
        if (!CredRead(TargetName(id), CredTypeGeneric, 0, out var credential))
        {
            var error = Marshal.GetLastPInvokeError();
            return error == ErrorNotFound ? null : throw Failure("read from", error);
        }

        try
        {
            return Encoding.UTF8.GetString(credential->CredentialBlob, checked((int)credential->CredentialBlobSize));
        }
        finally
        {
            CredFree(credential);
        }
    }

    public void Set(ApiKeyId id, string apiKey)
    {
        var secret = Encoding.UTF8.GetBytes(apiKey);

        fixed (char* targetName = TargetName(id))
        fixed (char* userName = id.Account)
        fixed (byte* blob = secret)
        {
            var credential = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = targetName,
                UserName = userName,
                CredentialBlob = blob,
                CredentialBlobSize = (uint)secret.Length,
                Persist = CredPersistLocalMachine
            };

            if (!CredWrite(&credential, 0))
                throw Failure("write to", Marshal.GetLastPInvokeError());
        }
    }

    public bool Delete(ApiKeyId id)
    {
        if (CredDelete(TargetName(id), CredTypeGeneric, 0))
            return true;

        var error = Marshal.GetLastPInvokeError();
        return error == ErrorNotFound ? false : throw Failure("delete from", error);
    }

    private static string TargetName(ApiKeyId id) => $"{OsKeyring.ServiceName}:{id.Account}";

    private static ApiKeyStoreException Failure(string operation, int error) =>
        new($"Failed to {operation} Windows Credential Manager (error {error}).", new Win32Exception(error));

    // CREDENTIALW
    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public char* TargetName;
        public char* Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public byte* CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public void* Attributes;
        public char* TargetAlias;
        public char* UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string targetName, uint type, uint flags, out Credential* credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(Credential* credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string targetName, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(void* buffer);
}
