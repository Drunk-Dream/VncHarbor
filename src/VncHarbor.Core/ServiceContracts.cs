namespace VncHarbor.Core;

/// <summary>Persist the whole snapshot so a group change and its members commit together.</summary>
public interface IConnectionRepository
{
    Catalogue Load();
    void Save(Catalogue catalogue);
}

public interface ICredentialCleanup
{
    Task DeletePasswordAsync(Guid connectionId, CancellationToken cancellationToken = default);
}

public interface ICredentialStore : ICredentialCleanup
{
    /// <summary>Returns an optional password for immediate use by the authorized viewer backend.</summary>
    Task<string?> ReadPasswordAsync(Guid connectionId, CancellationToken cancellationToken = default);

    Task SavePasswordAsync(Guid connectionId, string password, CancellationToken cancellationToken = default);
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
