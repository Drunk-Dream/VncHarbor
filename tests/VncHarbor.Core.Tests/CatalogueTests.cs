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
            Assert.Null(Catalogue.Empty.WithConnection(entry with { Port = port }).ValidationError());
        foreach (var port in new[] { -1, 0, 65536 })
            Assert.NotNull(Catalogue.Empty.WithConnection(entry with { Port = port }).ValidationError());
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
        Assert.NotNull(catalogue.WithConnection(desk.Duplicate() with { Name = "DESK" }).ValidationError());
        Assert.NotNull(catalogue.WithConnection(desk with { GroupId = Guid.NewGuid() }).ValidationError());
        Assert.NotNull((catalogue with { Groups = [new(Guid.NewGuid(), "favorites")] }).ValidationError());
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
        Assert.NotNull(restarted.RecoveryNotice);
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
        Assert.NotNull(store.RecoveryNotice);
        Assert.Equal(raw, File.ReadAllText(FilePath));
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
