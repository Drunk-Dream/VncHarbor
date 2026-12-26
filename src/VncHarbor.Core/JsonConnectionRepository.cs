using System.Text.Json;
using System.Text.Json.Serialization;

namespace VncHarbor.Core;

/// <summary>One instance per open catalogue. A stale editor must reload before writing.</summary>
public sealed class JsonConnectionRepository(string directory) : IConnectionRepository
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly string path = Path.Combine(directory, "connections.json");
    private string Backup => path + ".bak";
    private byte[]? original;
    private bool loaded;
    public string? RecoveryNotice { get; private set; }

    public Catalogue Load()
    {
        loaded = false;
        RecoveryNotice = null;
        original = Read(path);
        Catalogue result;
        try
        {
            result = original is null ? LoadMissingPrimary() : Parse(original);
        }
        catch (JsonException)
        {
            var backup = Read(Backup);
            try
            {
                result = backup is null ? throw new JsonException() : Parse(backup);
                RecoveryNotice = "Damaged catalogue. Showing the last backup. Saving will archive the damaged file.";
            }
            catch (JsonException)
            {
                result = Catalogue.Empty;
                RecoveryNotice = "No readable catalogue. Starting empty. Saving will archive the damaged file.";
            }
        }
        loaded = true;
        return result;
    }

    private Catalogue LoadMissingPrimary()
    {
        var backup = Read(Backup);
        if (backup is null) return Catalogue.Empty;

        try
        {
            var result = Parse(backup);
            RecoveryNotice = "Catalogue missing. Showing the last backup. Saving will recreate the catalogue and preserve the backup.";
            return result;
        }
        catch (JsonException ex)
        {
            // Do not treat a missing primary with an unreadable backup as a fresh start:
            // a later save would replace the only remaining recovery evidence.
            throw new InvalidDataException("Catalogue missing and backup is damaged.", ex);
        }
    }

    private static byte[]? Read(string file)
    {
        try { return File.ReadAllBytes(file); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static Catalogue Parse(byte[] data)
    {
        using var doc = JsonDocument.Parse(data);
        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty(nameof(Catalogue.Version), out var version) &&
            (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != Catalogue.Empty.Version))
            throw new NotSupportedException("Unsupported catalogue version.");

        var result = doc.Deserialize<Catalogue>(Options);
        if (result is null || result.ValidationError() is not null) throw new JsonException();
        return result;
    }

    public void Save(Catalogue catalogue)
    {
        if (!loaded) throw new InvalidOperationException("Load the catalogue before saving.");
        if (catalogue.Version != Catalogue.Empty.Version || catalogue.ValidationError() is not null)
            throw new InvalidDataException("Invalid catalogue.");

        var data = JsonSerializer.SerializeToUtf8Bytes(catalogue, Options);
        Directory.CreateDirectory(directory);
        using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        var current = Read(path);
        if ((current is null) != (original is null) || !current.AsSpan().SequenceEqual(original))
            throw new IOException("Catalogue changed on disk.");

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }

            if (original is null) File.Move(temp, path);
            else File.Replace(temp, path, RecoveryNotice is null ? Backup : path + ".damaged-" + Guid.NewGuid().ToString("N"));
            original = data;
            RecoveryNotice = null;
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
