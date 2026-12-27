using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VncHarbor.Core;

public enum CatalogueRecovery { DamagedWithBackup, DamagedWithoutBackup, MissingWithBackup }

/// <summary>One instance per open catalogue. A stale editor must reload before writing.</summary>
public sealed class JsonConnectionRepository(string directory, ICredentialStore? credentials = null) : IConnectionRepository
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
    private string Pending => path + ".credential-pending";
    private Catalogue? loaded;
    public bool CleanupPending { get; private set; }
    public CatalogueRecovery? Recovery { get; private set; }
    public string? RecoveryNotice => Recovery switch
    {
        CatalogueRecovery.DamagedWithBackup => "Damaged catalogue. Showing the last backup. Saving will archive the damaged file.",
        CatalogueRecovery.DamagedWithoutBackup => "No readable catalogue. Starting empty. Saving will archive the damaged file.",
        CatalogueRecovery.MissingWithBackup => "Catalogue missing. Showing the last backup. Saving will recreate the catalogue and preserve the backup.",
        _ => null
    };

    public Catalogue Load()
    {
        loaded = null;
        CleanupPending = false;
        Recovery = null;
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
                Recovery = CatalogueRecovery.DamagedWithBackup;
            }
            catch (JsonException)
            {
                result = Catalogue.Empty;
                Recovery = CatalogueRecovery.DamagedWithoutBackup;
            }
        }
        // Never reap against a stale snapshot or automatically accept a damaged catalogue.
        if (File.Exists(Pending))
        {
            CleanupPending = true;
            if (Recovery is null)
            {
                using var lease = Lock();
                CheckUnchanged();
                TryCleanup(result);
            }
        }
        loaded = result;
        return result;
    }

    private Catalogue LoadMissingPrimary()
    {
        var backup = Read(Backup);
        if (backup is null) return Catalogue.Empty;

        try
        {
            var result = Parse(backup);
            Recovery = CatalogueRecovery.MissingWithBackup;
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

    public void Save(Catalogue catalogue, SecureString? replacement = null)
    {
        if (loaded is null) throw new InvalidOperationException("Load the catalogue before saving.");
        if (catalogue.Version != Catalogue.Empty.Version || catalogue.ValidationError() is not null)
            throw new InvalidDataException("Invalid catalogue.");

        var change = CredentialChange.Find(loaded, catalogue);
        if (change?.After.HasValue != true ? replacement is not null : replacement is null || replacement.Length == 0)
            throw new InvalidDataException("A new credential reference requires a new password.");
        if (change is not null && credentials is null) throw new CredentialSaveException();

        var data = JsonSerializer.SerializeToUtf8Bytes(catalogue, Options);
        Directory.CreateDirectory(directory);
        using var lease = Lock();
        CheckUnchanged();
        TryCleanup(loaded);
        if (CleanupPending) throw new CredentialSaveException();

        // Only one in-flight change under the existing writer lock. Persist both IDs
        // before touching the vault so a crash on either side of Replace is retryable.
        if (change is not null)
            Publish(Pending, JsonSerializer.SerializeToUtf8Bytes(change), exists: false);

        try
        {
            if (replacement is not null)
            {
                var profile = catalogue.Connections.Single(c => c.Id == change!.ConnectionId);
                try { credentials!.SavePassword(profile, replacement); }
                catch (Exception) { throw new CredentialSaveException(); }
            }
            Publish(path, data, original is not null,
                Recovery is null ? Backup : path + ".damaged-" + Guid.NewGuid().ToString("N"));
        }
        catch
        {
            // A failed publish normally leaves the old primary intact. Never discard a
            // staged revision if the file system cannot confirm which revision is live.
            if (change is not null)
            {
                try { CheckUnchanged(); }
                catch (Exception) { loaded = null; throw new CredentialSaveException(reload: true); }
                TryCleanup(loaded);
            }
            throw;
        }

        if (change?.Before is Guid old)
        {
            try { credentials!.DeletePassword(change.ConnectionId, old); }
            catch (Exception)
            {
                // Delete failed. Restore the prior primary, then discard the staged
                // password. On double failure leave the marker and let reload decide.
                try
                {
                    if (original is null) File.Delete(path);
                    else Publish(path, original, exists: true);
                }
                catch (Exception) { loaded = null; throw new CredentialSaveException(reload: true); }
                TryCleanup(loaded);
                throw new CredentialSaveException();
            }
        }

        loaded = catalogue;
        original = data;
        Recovery = null;
        if (change is not null)
        {
            try { File.Delete(Pending); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CleanupPending = true; }
        }
    }

    private FileStream Lock() => new(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
        FileShare.None, 1, FileOptions.DeleteOnClose);

    private void CheckUnchanged()
    {
        var current = Read(path);
        if ((current is null) != (original is null) || !current.AsSpan().SequenceEqual(original))
            throw new IOException("Catalogue changed on disk.");
    }

    private void TryCleanup(Catalogue current)
    {
        try
        {
            var bytes = Read(Pending);
            if (bytes is not null)
            {
                var change = JsonSerializer.Deserialize<CredentialChange>(bytes, Options);
                if (credentials is null || change is null || change.ConnectionId == Guid.Empty ||
                    change.Before == Guid.Empty || change.After == Guid.Empty || change.Before == change.After)
                    throw new InvalidDataException();
                var live = current.Connections.SingleOrDefault(c => c.Id == change.ConnectionId)?.CredentialId;
                if (change.Before is Guid old && live != old) credentials.DeletePassword(change.ConnectionId, old);
                if (change.After is Guid staged && live != staged) credentials.DeletePassword(change.ConnectionId, staged);
                File.Delete(Pending);
            }
            CleanupPending = false;
        }
        catch (Exception) { CleanupPending = true; }
    }

    private static void Publish(string destination, byte[] data, bool exists, string? backup = null)
    {
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }

            if (exists) File.Replace(temp, destination, backup);
            else File.Move(temp, destination);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed record CredentialChange(Guid ConnectionId, Guid? Before, Guid? After)
    {
        public static CredentialChange? Find(Catalogue current, Catalogue next)
        {
            var previous = current.Connections.ToDictionary(c => c.Id);
            var updated = next.Connections.ToDictionary(c => c.Id);
            CredentialChange? change = null;
            foreach (var id in previous.Keys.Union(updated.Keys))
            {
                var before = previous.GetValueOrDefault(id);
                var after = updated.GetValueOrDefault(id);
                if (before?.CredentialId == after?.CredentialId)
                {
                    if (before?.RememberPassword == true && !before.SameAccount(after!))
                        throw new InvalidDataException("A changed address or account requires a new password or removal.");
                    continue;
                }
                if (change is not null) throw new InvalidDataException("Edit one saved password at a time.");
                change = new(id, before?.CredentialId, after?.CredentialId);
            }
            return change;
        }
    }
}

public sealed class CredentialSaveException(bool reload = false) : Exception(
    reload ? "Could not confirm the saved changes. Restart and check the connection before retrying."
           : "Windows could not update the saved password. Check Credential Manager and retry.")
{
    public bool ReloadRequired => reload;
}
