namespace VncHarbor.Core;

/// <summary>
/// Supplies the local, per-user data location without creating any files or directories.
/// </summary>
public static class AppPaths
{
    public static string DataDirectory => GetDataDirectory();

    /// <param name="localApplicationData">
    /// Absolute base directory, or null to use the current user's LocalApplicationData.
    /// </param>
    public static string GetDataDirectory(string? localApplicationData = null)
    {
        var root = localApplicationData ??
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (string.IsNullOrWhiteSpace(root))
        {
            throw new InvalidOperationException("Local application data directory is unavailable.");
        }

        if (!Path.IsPathFullyQualified(root))
        {
            throw new ArgumentException(
                "Local application data must be an absolute path.",
                nameof(localApplicationData));
        }

        return Path.Combine(Path.GetFullPath(root), "VncHarbor");
    }
}
