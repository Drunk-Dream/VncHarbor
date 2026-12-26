using System.Security;

namespace VncHarbor.Core;

/// <summary>Persist the whole snapshot so a group change and its members commit together.</summary>
public interface IConnectionRepository
{
    Catalogue Load();
    // A replacement is supplied separately and is never part of the serializable snapshot.
    void Save(Catalogue catalogue, SecureString? replacement = null);
}

public interface ICredentialCleanup
{
    /// <summary>Idempotent, scoped to this connection and this revision only.</summary>
    void DeletePassword(Guid connectionId, Guid credentialId);
}

public interface ICredentialStore : ICredentialCleanup
{
    /// <summary>
    /// Only for a user-initiated connection. Dispose immediately after handoff.
    /// Null means use the Viewer's prompt. If RememberPassword is set, also show ManualFallback.
    /// </summary>
    SecureString? ReadPassword(ConnectionProfile profile);
    const string ManualFallback = "Saved password unavailable. Enter it in TigerVNC or edit the connection to save it again.";

    void SavePassword(ConnectionProfile profile, SecureString replacement);
}

public interface IViewerBackend
{
    /// <summary>Opens the viewer or activates the existing session for the same connection.</summary>
    Task OpenOrActivateAsync(ConnectionProfile profile, CancellationToken cancellationToken = default);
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
