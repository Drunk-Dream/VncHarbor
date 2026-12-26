namespace VncHarbor.Core;

/// <summary>Portable manager-owned data location, independent of the working directory.</summary>
public static class AppPaths
{
    public static string DataDirectory => GetDataDirectory();

    /// <param name="applicationDirectory">Absolute application directory; defaults to the running application's base directory.</param>
    public static string GetDataDirectory(string? applicationDirectory = null)
    {
        var root = applicationDirectory ?? AppContext.BaseDirectory;
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("Application directory is unavailable.");
        if (!Path.IsPathFullyQualified(root))
            throw new ArgumentException("Application directory must be an absolute path.", nameof(applicationDirectory));

        return Path.Combine(Path.GetFullPath(root), "data");
    }

    /// <summary>Fail early when the portable directory cannot support atomic file writes.</summary>
    public static void EnsureWritable(string directory)
    {
        Directory.CreateDirectory(directory);
        var probe = Path.Combine(directory, ".write-test-" + Guid.NewGuid().ToString("N"));
        // CreateNew and DeleteOnClose avoid overwriting existing files or leaving probe files.
        using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 4096, FileOptions.DeleteOnClose);
        stream.WriteByte(0);
        stream.Flush(true);
    }
}
