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
        if (result is null || result.ValidationIssue() is not null) throw new JsonException();
        return result;
    }

    public void Save(Catalogue catalogue, SecureString? replacement = null)
    {
        EnsureValid(catalogue);
        var changes = CredentialChange.Find(loaded!, catalogue);
        if (changes.Length > 1) throw new InvalidDataException("Edit one saved password at a time.");
        var change = changes.SingleOrDefault();
        if (change?.After.HasValue != true ? replacement is not null : replacement is null || replacement.Length == 0)
            throw new InvalidDataException("A new credential reference requires a new password.");
        var passwords = new Dictionary<Guid, SecureString>();
        if (replacement is not null) passwords.Add(change!.ConnectionId, replacement);
        Persist(catalogue, changes, passwords);
    }

    /// <summary>Add profiles in one atomic catalogue commit. Existing groups, profiles
    /// and credential revisions must remain identical; the caller retains all secrets.</summary>
    public void Import(Catalogue catalogue, IReadOnlyDictionary<Guid, SecureString> newPasswords)
    {
        EnsureValid(catalogue);
        var old = loaded!;
        var profiles = catalogue.Connections.ToDictionary(c => c.Id);
        var groups = catalogue.Groups.ToDictionary(g => g.Id);
        if (old.Connections.Any(c => !profiles.TryGetValue(c.Id, out var value) || value != c) ||
            old.Groups.Any(g => !groups.TryGetValue(g.Id, out var value) || value != g))
            throw new InvalidDataException("Import cannot change existing catalogue entries.");
        var previousIds = old.Connections.Select(c => c.Id).ToHashSet();
        var added = catalogue.Connections.Where(c => !previousIds.Contains(c.Id)).ToArray();
        if (added.Length == 0 || added.Any(c => c.LastConnected is not null || c.ThumbnailTime is not null))
            throw new InvalidDataException("Import requires new profiles without local history.");
        var changes = CredentialChange.Find(old, catalogue);
        if (changes.Any(c => c.Before is not null || c.After is null) ||
            !changes.Select(c => c.ConnectionId).ToHashSet().SetEquals(newPasswords.Keys) ||
            newPasswords.Values.Any(p => p is null || p.Length == 0))
            throw new InvalidDataException("Import requires a password for each new credential reference.");
        var revisions = old.Connections.Where(c => c.CredentialId.HasValue)
            .Select(c => c.CredentialId!.Value).ToHashSet();
        if (changes.Any(c => !revisions.Add(c.After!.Value)))
            throw new InvalidDataException("Import credential revisions must be fresh.");
        Persist(catalogue, changes, newPasswords);
    }

    /// <summary>Remove precisely the intended profiles in one snapshot. Retire their
    /// passwords only after the catalogue commit; interrupted cleanup is retried
    /// from the existing durable credential marker, never by rolling back a
    /// partially retired group of revisions.</summary>
    public void DeleteConnections(Catalogue catalogue, IReadOnlyCollection<Guid> ids)
    {
        EnsureValid(catalogue);
        var old = loaded!;
        var removed = ids.ToHashSet();
        if (removed.Count == 0 || removed.Count != ids.Count ||
            !removed.IsSubsetOf(old.Connections.Select(c => c.Id)) ||
            !old.Groups.SequenceEqual(catalogue.Groups) ||
            !old.Connections.Where(c => !removed.Contains(c.Id)).SequenceEqual(catalogue.Connections))
            throw new InvalidDataException("Batch deletion must remove only intended profiles.");
        var changes = CredentialChange.Find(old, catalogue);
        if (changes.Any(c => c.Before is null || c.After is not null))
            throw new InvalidDataException("Batch deletion cannot add or replace a credential.");
        Persist(catalogue, changes, new Dictionary<Guid, SecureString>(), retireAfterCommit: true);
    }

    /// <summary>Only call for an explicit password-enabled export. The returned secret
    /// is owned and disposed by the exchange codec.</summary>
    public SecureString? ReadPasswordForExport(ConnectionProfile profile)
    {
        if (loaded is null || !loaded.Connections.Contains(profile) || !profile.RememberPassword) return null;
        return credentials?.ReadPassword(profile);
    }

    private void EnsureValid(Catalogue catalogue)
    {
        if (loaded is null) throw new InvalidOperationException("Load the catalogue before saving.");
        if (catalogue.Version != Catalogue.Empty.Version || catalogue.ValidationIssue() is not null)
            throw new InvalidDataException("Invalid catalogue.");
    }

    private void Persist(Catalogue catalogue, CredentialChange[] changes, IReadOnlyDictionary<Guid, SecureString> passwords,
        bool retireAfterCommit = false)
    {
        if (changes.Length != 0 && credentials is null) throw new CredentialSaveException();
        var data = JsonSerializer.SerializeToUtf8Bytes(catalogue, Options);
        Directory.CreateDirectory(directory);
        using var lease = Lock();
        CheckUnchanged();
        TryCleanup(loaded!);
        if (CleanupPending) throw new CredentialSaveException();

        // The marker contains only revision IDs, never secret material. Persist every
        // change before touching the vault or catalogue so interrupted imports and
        // multi-deletions can be reconciled against the live snapshot.
        if (changes.Length != 0)
            Publish(Pending, changes.Length == 1
                ? JsonSerializer.SerializeToUtf8Bytes(changes[0])
                : JsonSerializer.SerializeToUtf8Bytes(changes), exists: false);

        try
        {
            foreach (var (id, replacement) in passwords)
            {
                var profile = catalogue.Connections.Single(c => c.Id == id);
                try { credentials!.SavePassword(profile, replacement); }
                catch (Exception) { throw new CredentialSaveException(); }
            }
            Publish(path, data, original is not null,
                Recovery is null ? Backup : path + ".damaged-" + Guid.NewGuid().ToString("N"));
        }
        catch
        {
            if (changes.Length != 0)
            {
                try { CheckUnchanged(); }
                catch (Exception) { loaded = null; throw new CredentialSaveException(reload: true); }
                TryCleanup(loaded!);
            }
            throw;
        }

        // Preserve the existing single-profile rollback semantics. A batch deletion
        // instead commits the whole catalogue first: after retiring even one old
        // password, rolling back all profiles would leave a partial credential state.
        if (!retireAfterCommit && changes.Length == 1 && changes[0].Before is Guid old)
        {
            try { credentials!.DeletePassword(changes[0].ConnectionId, old); }
            catch (Exception)
            {
                try
                {
                    if (original is null) File.Delete(path);
                    else Publish(path, original, exists: true);
                }
                catch (Exception) { loaded = null; throw new CredentialSaveException(reload: true); }
                TryCleanup(loaded!);
                throw new CredentialSaveException();
            }
        }

        loaded = catalogue;
        original = data;
        Recovery = null;
        if (changes.Length != 0 && retireAfterCommit)
        {
            // A failed retirement does not undo a committed deletion. Leave the
            // marker for the existing scoped retry path and expose CleanupPending.
            TryCleanup(catalogue);
        }
        else if (changes.Length != 0)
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
                using var marker = JsonDocument.Parse(bytes);
                CredentialChange?[]? changes = marker.RootElement.ValueKind == JsonValueKind.Array
                    ? marker.RootElement.Deserialize<CredentialChange?[]>(Options)
                    : [marker.RootElement.Deserialize<CredentialChange>(Options)];
                if (credentials is null || changes is null || changes.Length == 0 ||
                    changes.Any(c => c is null || c.ConnectionId == Guid.Empty || c.Before == Guid.Empty ||
                        c.After == Guid.Empty || c.Before == c.After) ||
                    changes.Select(c => c!.ConnectionId).Distinct().Count() != changes.Length ||
                    (changes.Length > 1 &&
                        !changes.All(c => c!.Before is null && c.After is not null) &&
                        !changes.All(c => c!.Before is not null && c.After is null)))
                    throw new InvalidDataException();
                bool failed = false;
                foreach (var item in changes)
                {
                    var change = item!;
                    var live = current.Connections.SingleOrDefault(c => c.Id == change.ConnectionId)?.CredentialId;
                    if (change.Before is Guid old && live != old)
                        try { credentials.DeletePassword(change.ConnectionId, old); } catch (Exception) { failed = true; }
                    if (change.After is Guid staged && live != staged)
                        try { credentials.DeletePassword(change.ConnectionId, staged); } catch (Exception) { failed = true; }
                }
                if (failed) throw new IOException("Credential cleanup pending.");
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
        public static CredentialChange[] Find(Catalogue current, Catalogue next)
        {
            var previous = current.Connections.ToDictionary(c => c.Id);
            var updated = next.Connections.ToDictionary(c => c.Id);
            var changes = new List<CredentialChange>();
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
                changes.Add(new(id, before?.CredentialId, after?.CredentialId));
            }
            return changes.ToArray();
        }
    }
}

public sealed class CredentialSaveException(bool reload = false) : Exception(
    reload ? "Could not confirm the saved changes. Restart and check the connection before retrying."
           : "Windows could not update the saved password. Check Credential Manager and retry.")
{
    public bool ReloadRequired => reload;
}
