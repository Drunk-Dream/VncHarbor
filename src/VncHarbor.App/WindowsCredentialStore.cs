using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Generic, non-roaming credentials of the current Windows logon user.</summary>
internal sealed class WindowsCredentialStore : ICredentialStore
{
    private const uint Generic = 1, LocalMachine = 2;
    private const int NotFound = 1168, MaxBlobBytes = 5 * 512;

    private static string Target(Guid id, Guid revision) => $"VncHarbor/{id:N}/{revision:N}";

    // Detect a restored or manually edited profile pointing at a different account.
    // This is a consistency check, not a security boundary against the same Windows user.
    private static string Account(ConnectionProfile profile) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { profile.Host, profile.Port, profile.Username })));

    public void SavePassword(ConnectionProfile profile, SecureString replacement)
    {
        if (!profile.RememberPassword || profile.CredentialId is not Guid revision ||
            profile.Id == Guid.Empty || revision == Guid.Empty || replacement.Length is 0 or > MaxBlobBytes / 2)
            throw new CredentialSaveException();

        var entry = new Credential
        {
            Type = Generic, Persist = LocalMachine, TargetName = Target(profile.Id, revision),
            UserName = Account(profile), BlobSize = replacement.Length * sizeof(char)
        };
        entry.Blob = Marshal.SecureStringToBSTR(replacement);
        try
        {
            if (!ValidBlob(entry) || !CredWriteW(ref entry, 0)) throw new CredentialSaveException();
        }
        finally { Marshal.ZeroFreeBSTR(entry.Blob); }
    }

    public SecureString? ReadPassword(ConnectionProfile profile)
    {
        if (!profile.RememberPassword || profile.CredentialId is not Guid revision ||
            profile.Id == Guid.Empty || revision == Guid.Empty ||
            !CredReadW(Target(profile.Id, revision), Generic, 0, out var buffer)) return null;

        Credential entry = default;
        try
        {
            entry = Marshal.PtrToStructure<Credential>(buffer);
            if (entry.Persist != LocalMachine || entry.UserName != Account(profile) || !ValidBlob(entry))
                return null;

            var password = new SecureString();
            try
            {
                for (int i = 0; i < entry.BlobSize; i += sizeof(char))
                    password.AppendChar((char)Marshal.ReadInt16(entry.Blob, i));
                password.MakeReadOnly();
                return password;
            }
            catch { password.Dispose(); throw; }
        }
        finally
        {
            try
            {
                if (entry.Blob != IntPtr.Zero)
                    for (int i = 0; i < entry.BlobSize; i++) Marshal.WriteByte(entry.Blob, i, 0);
            }
            finally { CredFree(buffer); }
        }
    }

    // Application-defined blob: non-empty UTF-16LE, exact byte count, no terminator.
    private static bool ValidBlob(Credential entry)
    {
        if (entry.Blob == IntPtr.Zero || entry.BlobSize is <= 0 or > MaxBlobBytes || entry.BlobSize % 2 != 0)
            return false;

        bool expectLow = false;
        for (int i = 0; i < entry.BlobSize; i += sizeof(char))
        {
            var value = (char)Marshal.ReadInt16(entry.Blob, i);
            if (value == 0 || char.IsLowSurrogate(value) != expectLow) return false;
            expectLow = char.IsHighSurrogate(value);
        }
        return !expectLow;
    }

    public void DeletePassword(Guid connectionId, Guid credentialId)
    {
        if (!CredDeleteW(Target(connectionId, credentialId), Generic, 0) && Marshal.GetLastPInvokeError() != NotFound)
            throw new CredentialSaveException();
    }

    // wincred.h CREDENTIALW. The blob is a pointer, never a marshalled string.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string? TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int BlobSize;
        public IntPtr Blob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes, TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern bool CredWriteW([In] ref Credential credential, uint flags);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern void CredFree(IntPtr buffer);
}
