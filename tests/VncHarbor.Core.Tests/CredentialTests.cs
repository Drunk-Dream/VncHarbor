using System.Security;
using System.Text.Json;
using VncHarbor.Core;
using Xunit;

namespace VncHarbor.Core.Tests;

public sealed class CredentialTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("VncHarbor-credentials-");
    private readonly Vault vault = new();
    private readonly ConnectionProfile first = new(Guid.NewGuid(), "A", "a.example",
        CredentialId: Guid.NewGuid(), RememberPassword: true);
    private string FilePath => Path.Combine(folder.FullName, "connections.json");
    private string Marker => FilePath + ".credential-pending";
    private JsonConnectionRepository Open() => new(folder.FullName, vault);
    public void Dispose() => folder.Delete(recursive: true);

    private static SecureString Synthetic()
    {
        var password = new SecureString();
        foreach (var c in Guid.NewGuid().ToString("N")) password.AppendChar(c);
        return password;
    }

    private JsonConnectionRepository Seed()
    {
        var repo = Open();
        using var password = Synthetic();
        repo.Save(repo.Load().WithConnection(first), password);
        return repo;
    }

    [Fact]
    public void ValidatesBeforeWritingAndNeverReusesAChangedAccount()
    {
        var repo = Seed();
        using var password = Synthetic();
        foreach (var invalid in new[] {
            first with { Host = "b.example" }, first with { Port = 5999 }, first with { Username = "operator" },
            first with { CredentialId = null }, first with { CredentialId = Guid.Empty },
            first with { RememberPassword = false }, first with { CredentialId = Guid.NewGuid() } })
            Assert.Throws<InvalidDataException>(() => repo.Save(Catalogue.Empty.WithConnection(invalid)));

        var bad = first with { Name = "", CredentialId = Guid.NewGuid() };
        Assert.Throws<InvalidDataException>(() => repo.Save(Catalogue.Empty.WithConnection(bad), password));
        var renamed = first with { Name = "Renamed" };
        repo.Save(Catalogue.Empty.WithConnection(renamed));
        Assert.Equal(1, vault.Writes);
        Assert.Equal(0, vault.Deletes);
        Assert.Equal(renamed, Assert.Single(Open().Load().Connections));
    }

    [Fact]
    public void FailedWriteAndFailedRetirementKeepOriginalAndAllowRetry()
    {
        var repo = Seed();
        var stale = Open();
        stale.Load();
        using var password = Synthetic();
        var next = first with { CredentialId = Guid.NewGuid(), Host = "other.example" };
        var changed = Catalogue.Empty.WithConnection(next);
        vault.FailWrite = true;
        Assert.Throws<CredentialSaveException>(() => repo.Save(changed, password));
        Assert.Equal(first, Assert.Single(Open().Load().Connections));
        Assert.True(vault.Has(first));
        vault.FailWrite = false;
        vault.Refuse = first.CredentialId;
        Assert.Throws<CredentialSaveException>(() => repo.Save(changed, password));
        Assert.Equal(first, Assert.Single(Open().Load().Connections));
        Assert.True(vault.Has(first));
        Assert.False(vault.Has(next));
        Assert.False(File.Exists(Marker));
        vault.Refuse = null;
        repo.Save(changed, password);
        Assert.Throws<IOException>(() => stale.Save(Catalogue.Empty));
        Assert.True(vault.Has(next));
        Assert.False(vault.Has(first));

        // A backup can recover the old metadata but cannot select the replacement.
        File.Delete(FilePath);
        var restored = Assert.Single(Open().Load().Connections);
        Assert.Equal(first, restored);
        Assert.False(vault.Has(restored));
    }

    [Fact]
    public void FailedPublicationAndFailedCompensationRetryOnRestart()
    {
        var repo = Seed();
        var next = first with { CredentialId = Guid.NewGuid() };
        vault.Refuse = next.CredentialId;
        using var password = Synthetic();
        Directory.CreateDirectory(FilePath + ".bak");
        var error = Record.Exception(() => repo.Save(Catalogue.Empty.WithConnection(next), password));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.True(repo.CleanupPending && File.Exists(Marker));
        Assert.True(vault.Has(first) && vault.Has(next));
        Directory.Delete(FilePath + ".bak");
        vault.Refuse = null;
        Assert.Equal(first, Assert.Single(Open().Load().Connections));
        Assert.True(vault.Has(first));
        Assert.False(vault.Has(next) || File.Exists(Marker));
    }

    [Fact]
    public void RestartAfterPublicationRetiresOnlySupersededRevision()
    {
        Seed();
        var old = Guid.NewGuid();
        vault.Keys.Add((first.Id, old));
        File.WriteAllBytes(Marker, JsonSerializer.SerializeToUtf8Bytes(
            new { ConnectionId = first.Id, Before = old, After = first.CredentialId }));
        Assert.Equal(first, Assert.Single(Open().Load().Connections));
        Assert.True(vault.Has(first));
        Assert.False(vault.Keys.Contains((first.Id, old)) || File.Exists(Marker));
    }

    [Fact]
    public void AmbiguousRollbackRequiresReloadAndReconcilesAgainstLiveFile()
    {
        if (!OperatingSystem.IsWindows()) return; // Windows sharing modes prevent replacement.
        var repo = Seed();
        using var password = Synthetic();
        var next = first with { CredentialId = Guid.NewGuid() };
        FileStream? blockRollback = null;
        vault.Refuse = first.CredentialId;
        vault.BeforeFailure = () => blockRollback = File.OpenRead(FilePath);
        try
        {
            var error = Assert.Throws<CredentialSaveException>(() =>
                repo.Save(Catalogue.Empty.WithConnection(next), password));
            Assert.True(error.ReloadRequired);
            Assert.Throws<InvalidOperationException>(() => repo.Save(Catalogue.Empty));
            Assert.True(File.Exists(Marker) && vault.Has(first) && vault.Has(next));
        }
        finally { blockRollback?.Dispose(); }
        vault.Refuse = null;
        Assert.Equal(next, Assert.Single(Open().Load().Connections));
        Assert.True(vault.Has(next));
        Assert.False(vault.Has(first) || File.Exists(Marker));
    }

    [Fact]
    public void ImportCannotMutateExistingEntriesAndRequiresExactFreshCredentialReferences()
    {
        var repo = Seed();
        var current = repo.Load();
        var added = first with { Id = Guid.NewGuid(), Name = "Imported", CredentialId = Guid.NewGuid() };
        using var password = Synthetic();
        var passwords = new Dictionary<Guid, SecureString> { [added.Id] = password };
        var original = File.ReadAllBytes(FilePath);
        Assert.Throws<InvalidDataException>(() => repo.Import(current.WithConnection(first with { Host = "changed.example" })
            .WithConnection(added), passwords));
        Assert.Throws<InvalidDataException>(() => repo.Import(current.WithConnection(added),
            new Dictionary<Guid, SecureString>()));
        var reused = added with { CredentialId = first.CredentialId };
        Assert.Throws<InvalidDataException>(() => repo.Import(current.WithConnection(reused), passwords));
        Assert.Equal(original, File.ReadAllBytes(FilePath));
        Assert.True(vault.Has(first));
        Assert.False(vault.Has(added));
        Assert.Equal(1, vault.Writes);

        repo.Import(current.WithConnection(added), passwords);
        Assert.Equal(new[] { first, added }, Open().Load().Connections);
        Assert.True(vault.Has(first) && vault.Has(added));
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void InterruptedMultiImportCleanupRetainsLiveRevisionsAndRetriesOnlyOrphans()
    {
        Seed();
        var missingA = first with { Id = Guid.NewGuid(), Name = "Staged A", CredentialId = Guid.NewGuid() };
        var missingB = first with { Id = Guid.NewGuid(), Name = "Staged B", CredentialId = Guid.NewGuid() };
        vault.Keys.Add((missingA.Id, missingA.CredentialId!.Value));
        vault.Keys.Add((missingB.Id, missingB.CredentialId!.Value));
        File.WriteAllBytes(Marker, JsonSerializer.SerializeToUtf8Bytes(
            new[] { missingA, first, missingB }.Select(p => new
            {
                ConnectionId = p.Id,
                Before = (Guid?)null,
                After = p.CredentialId
            }).ToArray()));
        vault.Refuse = missingA.CredentialId;
        var restarted = Open();
        Assert.Equal(first, Assert.Single(restarted.Load().Connections));
        Assert.True(restarted.CleanupPending && File.Exists(Marker) && vault.Has(first) && vault.Has(missingA));
        Assert.False(vault.Has(missingB)); // one unavailable delete must not stop compensation of other entries
        vault.Refuse = null;
        restarted = Open();
        Assert.Equal(first, Assert.Single(restarted.Load().Connections));
        Assert.True(vault.Has(first));
        Assert.False(vault.Has(missingA) || vault.Has(missingB) || File.Exists(Marker) || restarted.CleanupPending);
    }

    [Fact]
    public void BatchDeleteRejectsWrongTargetsAndFailedPublicationPreservesAllCredentials()
    {
        var repo = Seed();
        var second = first with { Id = Guid.NewGuid(), Name = "B", CredentialId = Guid.NewGuid() };
        var kept = first with { Id = Guid.NewGuid(), Name = "Kept", CredentialId = Guid.NewGuid() };
        using var secret = Synthetic();
        var current = repo.Load().WithConnection(second);
        repo.Save(current, secret);
        current = current.WithConnection(kept);
        repo.Save(current, secret);
        var original = File.ReadAllBytes(FilePath);
        var next = current with { Connections = new[] { kept } };
        Guid[] targets = [first.Id, second.Id];

        Assert.Throws<InvalidDataException>(() => repo.DeleteConnections(next, [first.Id]));
        Assert.Throws<InvalidDataException>(() => repo.DeleteConnections(next, [first.Id, second.Id, second.Id]));
        Assert.Throws<InvalidDataException>(() => repo.DeleteConnections(next with
            { Connections = new[] { kept with { IsFavorite = true } } }, targets));
        Assert.Equal(original, File.ReadAllBytes(FilePath));
        Assert.Equal(0, vault.Deletes);

        // Force snapshot publication to fail after the pending marker is written.
        File.Delete(FilePath + ".bak");
        Directory.CreateDirectory(FilePath + ".bak");
        try
        {
            var error = Record.Exception(() => repo.DeleteConnections(next, targets));
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.Equal(original, File.ReadAllBytes(FilePath));
            Assert.Equal(current.Connections.ToArray(), Open().Load().Connections.ToArray());
            Assert.True(vault.Has(first) && vault.Has(second) && vault.Has(kept));
            Assert.Equal(0, vault.Deletes);
            Assert.False(File.Exists(Marker));
        }
        finally { Directory.Delete(FilePath + ".bak"); }

        repo.DeleteConnections(next, targets);
        Assert.Equal(kept, Assert.Single(Open().Load().Connections));
        Assert.True(vault.Has(kept));
        Assert.False(vault.Has(first) || vault.Has(second) || File.Exists(Marker));
    }

    [Fact]
    public void BatchDeleteCommitsAllBeforeCredentialRetirementAndRetriesFailedCleanup()
    {
        var repo = Seed();
        var second = first with { Id = Guid.NewGuid(), Name = "B", CredentialId = Guid.NewGuid() };
        var kept = first with { Id = Guid.NewGuid(), Name = "Kept", CredentialId = Guid.NewGuid() };
        using var secret = Synthetic();
        var current = repo.Load().WithConnection(second);
        repo.Save(current, secret);
        current = current.WithConnection(kept);
        repo.Save(current, secret);
        var next = current with { Connections = new[] { kept } };

        vault.Refuse = second.CredentialId;
        repo.DeleteConnections(next, [first.Id, second.Id]);
        // Vault may partially fail, but catalogue never contains only half the requested deletion.
        // The durable record is retained for retry, and unrelated credentials are untouched.
        Assert.True(repo.CleanupPending && File.Exists(Marker));
        Assert.False(vault.Has(first));
        Assert.True(vault.Has(second) && vault.Has(kept));
        var restarted = Open();
        Assert.Equal(kept, Assert.Single(restarted.Load().Connections));
        Assert.True(restarted.CleanupPending && File.Exists(Marker));
        Assert.True(vault.Has(second) && vault.Has(kept));

        vault.Refuse = null;
        restarted = Open();
        Assert.Equal(kept, Assert.Single(restarted.Load().Connections));
        Assert.True(vault.Has(kept));
        Assert.False(vault.Has(first) || vault.Has(second) || File.Exists(Marker) || restarted.CleanupPending);
    }

    private sealed class Vault : ICredentialStore
    {
        public HashSet<(Guid, Guid)> Keys { get; } = [];
        public int Writes, Deletes;
        public bool FailWrite;
        public Guid? Refuse;
        public Action? BeforeFailure;
        public bool Has(ConnectionProfile item) => Keys.Contains((item.Id, item.CredentialId!.Value));

        public void SavePassword(ConnectionProfile profile, SecureString replacement)
        {
            Writes++;
            if (FailWrite) throw new IOException();
            Keys.Add((profile.Id, profile.CredentialId!.Value));
        }

        public void DeletePassword(Guid connectionId, Guid credentialId)
        {
            Deletes++;
            if (credentialId == Refuse)
            {
                BeforeFailure?.Invoke();
                throw new IOException();
            }
            Keys.Remove((connectionId, credentialId));
        }

        public SecureString? ReadPassword(ConnectionProfile profile) => throw new InvalidOperationException();
    }
}
