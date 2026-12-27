using System.Text.Json;
using VncHarbor.Core;
using Xunit;

namespace VncHarbor.Core.Tests;

public sealed class CatalogueTests
{
    [Theory]
    [InlineData("desk")]
    [InlineData("a-1.lab.example")]
    [InlineData("192.0.2.255")]
    [InlineData("2001:db8::7")]
    [InlineData("::1")]
    [InlineData("::ffff:192.0.2.5")]
    public void AcceptsBareHostsAtPortBoundaries(string host)
    {
        var entry = new ConnectionProfile(Guid.NewGuid(), "Desk", host);
        Assert.Equal(5900, entry.Port);
        foreach (var port in new[] { 1, 5900, 65535 })
            Assert.Null(Catalogue.Empty.WithConnection(entry with { Port = port }).ValidationIssue());
        foreach (var port in new[] { -1, 0, 65536 })
            Assert.Equal(CatalogueValidationIssue.InvalidPort, Catalogue.Empty.WithConnection(entry with { Port = port }).ValidationIssue());
    }

    [Theory]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("a..example")]
    [InlineData("-opt")]
    [InlineData("desk-")]
    [InlineData("vnc://desk")]
    [InlineData("desk:1")]
    [InlineData("desk::5901")]
    [InlineData("[2001:db8::1]:5900")]
    [InlineData("2001:db8:::2")]
    [InlineData("256.1.1.1")]
    [InlineData("127.1")]
    [InlineData("010.0.0.1")]
    public void RejectsAmbiguousOrInvalidHosts(string host) => Assert.False(ConnectionProfile.ValidHost(host));

    [Fact]
    public void CopyDoesNotShareIdentityHistoryOrSecrets()
    {
        var id = Guid.NewGuid();
        var source = new ConnectionProfile(id, "Desk", "desk.example", 6000, Guid.NewGuid(), true,
            "operator", 8, 2, true, id, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var copy = source.Duplicate();
        Assert.NotEqual(id, copy.Id);
        Assert.Equal(new ConnectionProfile(copy.Id, "Desk (copy)", "desk.example", 6000,
            source.GroupId, true, "operator", 8, 2, true), copy);
    }

    [Fact]
    public void RejectsDuplicateNamesAndOrphanGroups()
    {
        var desk = new ConnectionProfile(Guid.NewGuid(), "Desk", "desk.example");
        var catalogue = Catalogue.Empty.WithConnection(desk);
        Assert.Equal(CatalogueValidationIssue.ConnectionNameInUse, catalogue.WithConnection(desk.Duplicate() with { Name = "DESK" }).ValidationIssue());
        Assert.Equal(CatalogueValidationIssue.UnknownGroup, catalogue.WithConnection(desk with { GroupId = Guid.NewGuid() }).ValidationIssue());
        Assert.Equal(CatalogueValidationIssue.GroupNameReservedOrInUse, (catalogue with { Groups = [new(Guid.NewGuid(), "favorites")] }).ValidationIssue());
    }
}

public sealed class CatalogueFileTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("VncHarbor-tests-");
    private string FilePath => Path.Combine(folder.FullName, "connections.json");
    private JsonConnectionRepository Open() => new(folder.FullName);
    public void Dispose() => folder.Delete(recursive: true);

    [Fact]
    public void PersistsIndependentIdsAndTypedFieldsAcrossRestarts()
    {
        var store = Open();
        var group = new ConnectionGroup(Guid.NewGuid(), "Lab");
        var a = new ConnectionProfile(Guid.NewGuid(), "A", "2001:db8::1", 6001, group.Id,
            true, "operator", 9, 0, false, LastConnected: DateTimeOffset.UnixEpoch);
        var b = new ConnectionProfile(Guid.NewGuid(), "B", "192.0.2.1");
        var data = store.Load() with { Groups = [group], Connections = [a, b] };
        store.Save(data);
        using var json = JsonDocument.Parse(File.ReadAllBytes(FilePath));
        var row = json.RootElement.GetProperty("Connections")[0];
        Assert.Equal("2001:db8::1", row.GetProperty("Host").GetString());
        Assert.Equal(6001, row.GetProperty("Port").GetInt32());
        Assert.False(row.GetProperty("RememberPassword").GetBoolean());
        Assert.False(row.TryGetProperty("Password", out _));

        var restarted = Open();
        var saved = restarted.Load();
        Assert.Equal(group, Assert.Single(saved.Groups));
        Assert.Equal(new[] { a, b }, saved.Connections);
        var updated = a with { Name = "Renamed", GroupId = null };
        restarted.Save(saved.WithConnection(updated));
        Assert.Equal(new[] { b, updated }, Open().Load().Connections);
        restarted.Save(saved.WithoutGroup(group.Id) with { Connections = [b] });
        Assert.Equal(b, Assert.Single(Open().Load().Connections));
        Assert.Empty(Open().Load().Groups);
    }

    [Fact]
    public void RecoversLastValidBackupAndArchivesOriginalOnNextSave()
    {
        var store = Open();
        var first = new ConnectionProfile(Guid.NewGuid(), "First", "first.example");
        store.Save(store.Load().WithConnection(first));
        store.Save(Catalogue.Empty);
        File.WriteAllText(FilePath, "{bad");
        var restarted = Open();
        var restored = restarted.Load();
        Assert.Equal(first, Assert.Single(restored.Connections));
        Assert.Equal(CatalogueRecovery.DamagedWithBackup, restarted.Recovery);
        Assert.Equal("{bad", File.ReadAllText(FilePath));
        restarted.Save(restored);
        Assert.Equal("{bad", File.ReadAllText(Assert.Single(Directory.GetFiles(folder.FullName, "*.damaged-*"))));
        Assert.Equal(first, Assert.Single(Open().Load().Connections));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"Version":1,"Groups":[],"Connections":[null]}""")]
    public void CorruptWithoutBackupStaysIntactUntilExplicitSave(string raw)
    {
        File.WriteAllText(FilePath, raw);
        var store = Open();
        Assert.Empty(store.Load().Connections);
        Assert.Equal(CatalogueRecovery.DamagedWithoutBackup, store.Recovery);
        Assert.Equal(raw, File.ReadAllText(FilePath));
    }

    [Fact]
    public void MissingPrimaryRecoversBackupAndPreservesItWhenSaving()
    {
        var store = Open();
        var original = new ConnectionProfile(Guid.NewGuid(), "Original", "original.example");
        store.Save(store.Load().WithConnection(original));
        store.Save(Catalogue.Empty);
        var backupPath = FilePath + ".bak";
        var backupBytes = File.ReadAllBytes(backupPath);
        File.Delete(FilePath);

        var restarted = Open();
        var recovered = restarted.Load();
        Assert.Equal(original, Assert.Single(recovered.Connections));
        Assert.Equal(CatalogueRecovery.MissingWithBackup, restarted.Recovery);
        Assert.False(File.Exists(FilePath));
        Assert.Equal(backupBytes, File.ReadAllBytes(backupPath));

        var recoveredAndEdited = recovered.WithConnection(original with { Name = "Restored" });
        restarted.Save(recoveredAndEdited);
        Assert.Equal(backupBytes, File.ReadAllBytes(backupPath));
        Assert.Equal(recoveredAndEdited.Connections, Open().Load().Connections);
        Assert.Null(restarted.Recovery);

        // The subsequent normal save may rotate the backup, but only to a readable
        // previous catalogue (the restored and edited primary).
        var restoredBytes = File.ReadAllBytes(FilePath);
        restarted.Save(Catalogue.Empty);
        Assert.Equal(restoredBytes, File.ReadAllBytes(backupPath));
    }

    [Fact]
    public void MissingPrimaryWithCorruptBackupFailsClosed()
    {
        const string damaged = "{bad";
        var backupPath = FilePath + ".bak";
        File.WriteAllText(backupPath, damaged);
        var store = Open();

        Assert.Throws<InvalidDataException>(() => store.Load());
        Assert.Throws<InvalidOperationException>(() => store.Save(Catalogue.Empty));
        Assert.False(File.Exists(FilePath));
        Assert.Equal(damaged, File.ReadAllText(backupPath));
    }

    [Fact]
    public void MissingPrimaryWithUnsupportedBackupVersionFailsClosed()
    {
        const string future = """{"Version":2,"Groups":[],"Connections":[]}""";
        var backupPath = FilePath + ".bak";
        File.WriteAllText(backupPath, future);
        var store = Open();

        Assert.Throws<NotSupportedException>(() => store.Load());
        Assert.Throws<InvalidOperationException>(() => store.Save(Catalogue.Empty));
        Assert.False(File.Exists(FilePath));
        Assert.Equal(future, File.ReadAllText(backupPath));
    }

    [Fact]
    public void NeverOverwritesUnknownVersionOrAnotherWriter()
    {
        var first = Open();
        var stale = Open();
        first.Load();
        stale.Load();
        var profile = new ConnectionProfile(Guid.NewGuid(), "New", "new.example");
        first.Save(Catalogue.Empty.WithConnection(profile));
        Assert.Throws<IOException>(() => stale.Save(Catalogue.Empty));
        Assert.Equal(profile, Assert.Single(Open().Load().Connections));
        Assert.Empty(Directory.GetFiles(folder.FullName, "*.tmp"));

        const string future = """{"Version":2,"Groups":[],"Connections":[]}""";
        File.WriteAllText(FilePath, future);
        Assert.Throws<NotSupportedException>(() => first.Load());
        Assert.Throws<InvalidOperationException>(() => first.Save(Catalogue.Empty));
        Assert.Equal(future, File.ReadAllText(FilePath));
    }
}
