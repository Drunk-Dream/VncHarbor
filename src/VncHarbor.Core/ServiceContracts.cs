namespace VncHarbor.Core;

/// <summary>Nonsecret connection settings; credentials are stored separately.</summary>
public sealed record ConnectionProfile(Guid Id, string Name, string Host, int Port = 5900);

public interface IConnectionRepository
{
    Task<IReadOnlyList<ConnectionProfile>> ListAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(ConnectionProfile profile, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid connectionId, CancellationToken cancellationToken = default);
}

public interface ICredentialStore
{
    /// <summary>Returns an optional password for immediate use by the authorized viewer backend.</summary>
    Task<string?> ReadPasswordAsync(Guid connectionId, CancellationToken cancellationToken = default);

    Task SavePasswordAsync(Guid connectionId, string password, CancellationToken cancellationToken = default);

    Task DeletePasswordAsync(Guid connectionId, CancellationToken cancellationToken = default);
}

public interface IViewerBackend
{
    /// <summary>Opens the viewer or activates the existing session for the same connection.</summary>
    Task OpenOrActivateAsync(ConnectionProfile profile, CancellationToken cancellationToken = default);
}

public interface IPreviewCapture
{
    /// <summary>
    /// Captures a preview of an active, confirmed desktop session.
    /// Implementations return null when no safe frame can be captured.
    /// </summary>
    Task<byte[]?> CaptureAsync(Guid connectionId, CancellationToken cancellationToken = default);
}
