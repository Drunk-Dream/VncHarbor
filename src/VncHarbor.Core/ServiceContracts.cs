using System.Security;

namespace VncHarbor.Core;

/// <summary>Persist the whole snapshot so a group change and its members commit together.</summary>
public interface IConnectionRepository
{
    Catalogue Load();
    // A replacement is supplied separately and is never part of the serializable snapshot.
    void Save(Catalogue catalogue, SecureString? replacement = null);
    // Whole-snapshot deletion; stores with separate credentials can defer
    // post-commit retirement through their existing durable cleanup mechanism.
    void DeleteConnections(Catalogue catalogue, IReadOnlyCollection<Guid> ids) => Save(catalogue);
}

public interface ICredentialCleanup
{
    /// <summary>Idempotent, scoped to this connection and this revision only.</summary>
    void DeletePassword(Guid connectionId, Guid credentialId);
}

public interface ICredentialStore : ICredentialCleanup
{
    /// <summary>
    /// Only for a user-initiated connection or explicitly password-enabled export. Dispose immediately after use.
    /// Null means use the Viewer's prompt. If RememberPassword is set, notify the user that the saved credential was unavailable.
    /// </summary>
    SecureString? ReadPassword(ConnectionProfile profile);

    void SavePassword(ConnectionProfile profile, SecureString replacement);
}

public interface IPreviewCleanup
{
    Task DeletePreviewAsync(Guid connectionId, CancellationToken cancellationToken = default);
}

public interface IPreviewCapture : IPreviewCleanup
{
    /// <summary>
    /// Captures a preview of an active, confirmed desktop session.
    /// Implementations return null when no safe frame can be captured.
    /// </summary>
    Task<byte[]?> CaptureAsync(Guid connectionId, CancellationToken cancellationToken = default);
}
