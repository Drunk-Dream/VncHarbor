using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using VncHarbor.Core;
using Xunit;

namespace VncHarbor.Core.Tests;

public sealed class ConnectionExchangeTests
{
    private static SecureString Secret(string value)
    {
        var result = new SecureString();
        foreach (char c in value) result.AppendChar(c);
        result.MakeReadOnly();
        return result;
    }

    // Synthetic secrets only; compare without converting the decoded SecureString to a managed string.
    private static bool Matches(SecureString password, string expected)
    {
        if (password.Length != expected.Length) return false;
        var chars = Marshal.SecureStringToBSTR(password);
        try
        {
            for (int i = 0; i < expected.Length; i++)
                if ((char)Marshal.ReadInt16(chars, i * sizeof(char)) != expected[i]) return false;
            return true;
        }
        finally { Marshal.ZeroFreeBSTR(chars); }
    }

    private static Catalogue Fixture()
    {
        var group = new ConnectionGroup(Guid.NewGuid(), "实验室");
        var profile = new ConnectionProfile(Guid.NewGuid(), "合成数据 🌊", "2001:db8::5", 6101, group.Id,
            true, "operator", 7, 3, true, Guid.NewGuid(), true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        return new(1, [group], [profile, new(Guid.NewGuid(), "Another", "sample.example")]);
    }

    [Fact]
    public void StandardExportUsesOnlySelectedMetadataAndNoCredentialReferences()
    {
        var catalogue = Fixture();
        var selected = catalogue.Connections[0];
        byte[] file = ConnectionExchange.Write(catalogue, [selected]);
        Assert.False(ConnectionExchange.IsEncrypted(file));
        var json = JsonNode.Parse(file)!.AsObject();
        var row = json["connections"]!.AsArray().Single()!.AsObject();
        Assert.DoesNotContain("password", row.Select(k => k.Key));
        Assert.DoesNotContain("credentialId", row.Select(k => k.Key));
        Assert.DoesNotContain("id", row.Select(k => k.Key));
        Assert.DoesNotContain("lastConnected", row.Select(k => k.Key));
        Assert.DoesNotContain("thumbnailTime", row.Select(k => k.Key));
        Assert.DoesNotContain(selected.CredentialId!.Value.ToString(), Encoding.UTF8.GetString(file));
        using var document = ConnectionExchange.Read(file);
        var entry = Assert.Single(document.Connections);
        Assert.Equal(new ExchangeConnection(selected.Name, selected.Host, selected.Port, "实验室",
            true, selected.Username, 7, 3, true), entry);
        Assert.False(document.IsEncrypted);
    }

    [Fact]
    public void EncryptedExportProtectsMetadataAndPasswordAndUsesFreshSaltAndNonce()
    {
        var catalogue = Fixture();
        using var phrase = Secret("synthetic passphrase 🌊");
        const string synthetic = "合成凭据-🙂";
        var calls = new List<Guid>();
        SecureString? returned = null;
        SecureString? Read(ConnectionProfile profile)
        {
            calls.Add(profile.Id);
            returned = Secret(synthetic);
            return returned;
        }
        byte[] first = ConnectionExchange.Write(catalogue, catalogue.Connections, phrase, Read);
        Assert.Equal(catalogue.Connections[0].Id, Assert.Single(calls));
        Assert.Throws<ObjectDisposedException>(() => _ = returned!.Length);
        var envelope = JsonNode.Parse(first)!.AsObject();
        Assert.DoesNotContain("connections", envelope.Select(k => k.Key));
        string text = Encoding.UTF8.GetString(first);
        Assert.DoesNotContain("sample.example", text);
        Assert.DoesNotContain("operator", text);
        Assert.DoesNotContain(synthetic, text);
        Assert.True(ConnectionExchange.IsEncrypted(first));
        Assert.Throws<ConnectionExchangePasswordRequiredException>(() => ConnectionExchange.Read(first));
        using var document = ConnectionExchange.Read(first, phrase);
        Assert.True(document.IsEncrypted);
        Assert.Equal(2, document.Connections.Count);
        var entry = document.Connections[0];
        Assert.Equal(catalogue.Connections[0].Name, entry.Name);
        Assert.NotNull(entry.Password);
        Assert.True(Matches(entry.Password!, synthetic));
        Assert.Null(document.Connections[1].Password);

        byte[] second = ConnectionExchange.Write(catalogue, catalogue.Connections, phrase, _ => Secret(synthetic));
        var next = JsonNode.Parse(second)!.AsObject();
        Assert.NotEqual(envelope["salt"]!.GetValue<string>(), next["salt"]!.GetValue<string>());
        Assert.NotEqual(envelope["nonce"]!.GetValue<string>(), next["nonce"]!.GetValue<string>());
        Assert.NotEqual(envelope["ciphertext"]!.GetValue<string>(), next["ciphertext"]!.GetValue<string>());
    }

    [Fact]
    public void WrongPassphraseAndTamperNeverYieldPlaintext()
    {
        var catalogue = Fixture();
        using var phrase = Secret("correct synthetic phrase");
        byte[] file = ConnectionExchange.Write(catalogue, catalogue.Connections, phrase, _ => Secret("fixture-only"));
        using var wrong = Secret("wrong synthetic phrase");
        Assert.ThrowsAny<CryptographicException>(() => ConnectionExchange.Read(file, wrong));
        foreach (string field in new[] { "ciphertext", "tag", "nonce", "salt" })
        {
            var node = JsonNode.Parse(file)!.AsObject();
            byte[] bytes = Convert.FromBase64String(node[field]!.GetValue<string>());
            bytes[0] ^= 0x80;
            node[field] = Convert.ToBase64String(bytes);
            Assert.ThrowsAny<CryptographicException>(() => ConnectionExchange.Read(Encoding.UTF8.GetBytes(node.ToJsonString()), phrase));
        }
        var modified = JsonNode.Parse(file)!.AsObject();
        modified["iterations"] = int.MaxValue;
        Assert.Throws<InvalidDataException>(() => ConnectionExchange.Read(Encoding.UTF8.GetBytes(modified.ToJsonString()), phrase));
        modified["iterations"] = 600000;
        modified["kdf"] = "unknown";
        Assert.Throws<InvalidDataException>(() => ConnectionExchange.Read(Encoding.UTF8.GetBytes(modified.ToJsonString()), phrase));
    }

    [Fact]
    public void ExportFailsInsteadOfSilentlyOmittingAnUnavailableRequestedCredential()
    {
        var catalogue = Fixture();
        using var phrase = Secret("export passphrase");
        Assert.Throws<ConnectionExchangeCredentialUnavailableException>(() =>
            ConnectionExchange.Write(catalogue, catalogue.Connections, phrase, _ => null));
        using var shortPhrase = Secret("seven");
        int reads = 0;
        Assert.Throws<InvalidDataException>(() => ConnectionExchange.Write(catalogue, catalogue.Connections,
            shortPhrase, _ => { reads++; return Secret("secret"); }));
        Assert.Equal(0, reads);
        Assert.Throws<InvalidDataException>(() => ConnectionExchange.Write(catalogue, [catalogue.Connections[0] with { Port = 42 }]));
    }

    [Fact]
    public void InvalidFieldsAndUnencryptedPasswordAreRejectedBeforeDocumentReturned()
    {
        var catalogue = Fixture();
        byte[] valid = ConnectionExchange.Write(catalogue, catalogue.Connections);
        foreach (var (field, value) in new (string, JsonNode?)[]
        {
            ("port", JsonValue.Create(65536)), ("host", JsonValue.Create("bad host")),
            ("name", JsonValue.Create(" leading")), ("quality", JsonValue.Create(10)),
            ("compression", JsonValue.Create(-1)), ("group", JsonValue.Create(Catalogue.Favorites)),
            ("viewOnly", JsonValue.Create(1)), ("favorite", null),
            ("password", JsonValue.Create("c2VjcmV0")), ("credentialId", JsonValue.Create(Guid.NewGuid().ToString())),
            ("id", JsonValue.Create(Guid.NewGuid().ToString()))
        })
        {
            var root = JsonNode.Parse(valid)!.AsObject();
            root["connections"]!.AsArray()[1]!.AsObject()[field] = value;
            Assert.Throws<InvalidDataException>(() => ConnectionExchange.Read(Encoding.UTF8.GetBytes(root.ToJsonString())));
        }
        var duplicateProperty = Encoding.UTF8.GetString(valid).Replace("\"port\":6101", "\"port\":6101,\"port\":6102",
            StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ConnectionExchange.Read(Encoding.UTF8.GetBytes(duplicateProperty)));
        var unsupported = JsonNode.Parse(valid)!.AsObject();
        unsupported["version"] = 2;
        Assert.Throws<InvalidDataException>(() => ConnectionExchange.Read(Encoding.UTF8.GetBytes(unsupported.ToJsonString())));
        Assert.Throws<InvalidDataException>(() => ConnectionExchange.Read(new byte[ConnectionExchange.MaximumFileBytes + 1]));
        Assert.Throws<InvalidDataException>(() => ConnectionExchange.Read("{"u8.ToArray()));
    }

    [Fact]
    public void DuplicateIncomingNamesRemainAvailableForExplicitConflictResolution()
    {
        var catalogue = Fixture();
        var root = JsonNode.Parse(ConnectionExchange.Write(catalogue, catalogue.Connections))!.AsObject();
        var entries = root["connections"]!.AsArray();
        entries[1]!["name"] = catalogue.Connections[0].Name;
        using var result = ConnectionExchange.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
        Assert.Equal(2, result.Connections.Count);
        Assert.Equal(result.Connections[0].Name, result.Connections[1].Name);
        Assert.NotEqual(result.Connections[0].Host, result.Connections[1].Host);
    }
}
