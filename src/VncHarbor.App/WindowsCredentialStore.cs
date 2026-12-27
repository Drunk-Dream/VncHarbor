using System.Runtime.InteropServices;
using System.Security;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Generic, non-roaming credentials of the current Windows logon user.</summary>
internal sealed class WindowsCredentialStore(LocalDiagnostics? diagnostics = null) : ICredentialStore
{
    private const uint Generic = 1, LocalMachine = 2;
    private const int NotFound = 1168, MaxBlobBytes = 5 * 512;

    private static string Target(Guid id, Guid revision) => $"VncHarbor/{id:N}/{revision:N}";

    // Detect a restored or manually edited profile pointing at a different account.
    // This is a consistency check, not a security boundary against the same Windows user.
    private static string Account(ConnectionProfile profile) => ConnectionAccount.Digest(profile);

    public void SavePassword(ConnectionProfile profile, SecureString replacement)
    {
        int error = 0;
        try
        {
            SaveCore(profile, replacement, out error);
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.CredentialWrite, DiagnosticStatus.Succeeded);
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.CredentialWrite, DiagnosticStatus.Failed,
                error != 0 ? new System.ComponentModel.Win32Exception(error) : ex);
            throw;
        }
    }

    private static void SaveCore(ConnectionProfile profile, SecureString replacement, out int error)
    {
        error = 0;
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
            if (!ValidBlob(entry)) throw new CredentialSaveException();
            if (!CredWriteW(ref entry, 0))
            {
                error = Marshal.GetLastPInvokeError();
                throw new CredentialSaveException();
            }
        }
        finally { Marshal.ZeroFreeBSTR(entry.Blob); }
    }

    public SecureString? ReadPassword(ConnectionProfile profile)
    {
        if (!profile.RememberPassword) return null;
        try
        {
            var secret = ReadCore(profile, out int error);
            DiagnosticStatus status = secret != null ? DiagnosticStatus.Succeeded :
                error == NotFound ? DiagnosticStatus.NotFound : error != 0 ? DiagnosticStatus.Failed : DiagnosticStatus.Unavailable;
            diagnostics?.WriteOutcome(secret is null ? DiagnosticLevel.Warning : DiagnosticLevel.Info,
                DiagnosticEvent.CredentialRead, status, error != 0 && error != NotFound ? new System.ComponentModel.Win32Exception(error) : null);
            return secret;
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.CredentialRead, DiagnosticStatus.Failed, ex);
            throw;
        }
    }

    private static SecureString? ReadCore(ConnectionProfile profile, out int error)
    {
        error = 0;
        if (profile.CredentialId is not Guid revision || profile.Id == Guid.Empty || revision == Guid.Empty)
            return null;
        if (!CredReadW(Target(profile.Id, revision), Generic, 0, out var buffer))
        {
            error = Marshal.GetLastPInvokeError();
            return null;
        }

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
        try
        {
            bool removed = CredDeleteW(Target(connectionId, credentialId), Generic, 0);
            int error = removed ? 0 : Marshal.GetLastPInvokeError();
            if (!removed && error != NotFound)
            {
                diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.CredentialDelete, DiagnosticStatus.Failed,
                    new System.ComponentModel.Win32Exception(error));
                throw new CredentialSaveException();
            }
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.CredentialDelete,
                removed ? DiagnosticStatus.Succeeded : DiagnosticStatus.NotFound);
        }
        catch (CredentialSaveException) { throw; }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.CredentialDelete, DiagnosticStatus.Failed, ex);
            throw;
        }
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

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool CredWriteW([In] ref Credential credential, uint flags);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern void CredFree(IntPtr buffer);
}
