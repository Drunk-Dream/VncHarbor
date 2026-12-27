using System.Buffers;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VncHarbor.Core;

/// <summary>Exchange metadata only; an optional secret belongs to the enclosing ExchangeDocument.</summary>
public sealed record ExchangeConnection(string Name, string Host, int Port, string? Group,
    bool IsFavorite, string? Username, int? Quality, int? Compression, bool? ViewOnly,
    SecureString? Password = null);

public sealed class ExchangeDocument : IDisposable
{
    internal ExchangeDocument(IReadOnlyList<ExchangeConnection> connections, bool encrypted)
    {
        Connections = connections;
        IsEncrypted = encrypted;
    }

    public IReadOnlyList<ExchangeConnection> Connections { get; }
    public bool IsEncrypted { get; }

    public void Dispose()
    {
        foreach (var entry in Connections) entry.Password?.Dispose();
    }
}

public sealed class ConnectionExchangePasswordRequiredException()
    : CryptographicException("A passphrase is required for this exchange file.") { }

public sealed class ConnectionExchangeCredentialUnavailableException()
    : InvalidOperationException("A saved password is unavailable for export.") { }

/// <summary>A bounded, independent connection exchange. No file, catalogue, vault or Viewer mutation.</summary>
public static class ConnectionExchange
{
    public const int MaximumFileBytes = 16 * 1024 * 1024;
    public const int MinimumPassphraseLength = 8;
    public const int MaximumPassphraseLength = 1024;
    public const int MaximumConnections = 5000;
    public const int MaximumTextLength = 4096;
    private const int MaximumPasswordLength = 1280; // Windows generic credential size: 2560 UTF-16 bytes.
    private const int Version = 1;
    private const int Iterations = 600_000;
    private const string Format = "VncHarbor-connections";
    private const string Kdf = "PBKDF2-HMAC-SHA256";
    private const string Cipher = "AES-256-GCM";
    private static readonly byte[] Aad = "VncHarbor-connections/v1|PBKDF2-HMAC-SHA256|600000|AES-256-GCM"u8.ToArray();
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = 12 };

    public static bool IsEncrypted(ReadOnlyMemory<byte> file)
    {
        using var root = Parse(file);
        return ValidateEnvelope(root.RootElement);
    }

    /// <summary>Returned passwords are owned by the document. The caller retains its passphrase.</summary>
    public static ExchangeDocument Read(ReadOnlyMemory<byte> file, SecureString? passphrase = null)
    {
        using var doc = Parse(file);
        var root = doc.RootElement;
        bool encrypted = ValidateEnvelope(root);
        if (!encrypted) return ReadConnections(root, false);
        if (passphrase is null) throw new ConnectionExchangePasswordRequiredException();

        // Fixed version-1 algorithms, lengths and work factor are checked before deriving a key.
        byte[] salt = Bytes(root, "salt", 16, 16);
        byte[] nonce = Bytes(root, "nonce", 12, 12);
        byte[] tag = Bytes(root, "tag", 16, 16);
        byte[] ciphertext = Bytes(root, "ciphertext", 1, MaximumFileBytes);
        byte[] plaintext = new byte[ciphertext.Length];
        byte[]? key = null;
        try
        {
            key = Derive(passphrase, salt, creating: false);
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Aad);
            using var payload = Parse(plaintext);
            ExactProperties(payload.RootElement, ["connections"], []);
            return ReadConnections(payload.RootElement, true);
        }
        finally
        {
            if (key is not null) CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>When a passphrase is supplied, the callback returns a fresh password to be disposed by this method.</summary>
    public static byte[] Write(Catalogue catalogue, IEnumerable<ConnectionProfile> profiles,
        SecureString? passphrase = null, Func<ConnectionProfile, SecureString?>? readPassword = null)
    {
        if (catalogue.Version != Catalogue.Empty.Version || catalogue.ValidationIssue() is not null) throw Invalid();
        bool encrypted = passphrase is not null;
        if (encrypted && readPassword is null) throw new ArgumentNullException(nameof(readPassword));
        if (!encrypted && readPassword is not null) throw new ArgumentException("A passphrase is required for password export.");
        if (encrypted && passphrase!.Length is < MinimumPassphraseLength or > MaximumPassphraseLength)
            throw Invalid();

        var entries = profiles.Take(MaximumConnections + 1).ToArray();
        if (entries.Length is 0 or > MaximumConnections) throw Invalid();
        var local = catalogue.Connections.ToDictionary(c => c.Id);
        var groups = catalogue.Groups.ToDictionary(g => g.Id, g => g.Name);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in entries)
        {
            if (profile is null || !local.TryGetValue(profile.Id, out var saved) || saved != profile || !names.Add(profile.Name))
                throw Invalid();
            ValidateMetadata(profile.Name, profile.Host, profile.Port,
                profile.GroupId is Guid group ? groups[group] : null, profile.Username, profile.Quality, profile.Compression);
        }

        // A fixed-size buffer never grows by copying old plaintext into abandoned managed arrays.
        using var payload = new BoundedBuffer();
        using (var writer = new Utf8JsonWriter(payload))
        {
            writer.WriteStartObject();
            if (!encrypted) Header(writer, false);
            writer.WriteStartArray("connections");
            foreach (var profile in entries)
            {
                writer.WriteStartObject();
                writer.WriteString("name", profile.Name);
                writer.WriteString("host", profile.Host);
                writer.WriteNumber("port", profile.Port);
                writer.WriteString("group", profile.GroupId is Guid group ? groups[group] : null);
                writer.WriteBoolean("favorite", profile.IsFavorite);
                writer.WriteString("username", profile.Username);
                if (profile.Quality is int quality) writer.WriteNumber("quality", quality); else writer.WriteNull("quality");
                if (profile.Compression is int compression) writer.WriteNumber("compression", compression); else writer.WriteNull("compression");
                if (profile.ViewOnly is bool viewOnly) writer.WriteBoolean("viewOnly", viewOnly); else writer.WriteNull("viewOnly");

                if (encrypted && profile.RememberPassword)
                {
                    SecureString? password;
                    try { password = readPassword!(profile); }
                    catch (Exception) { throw new ConnectionExchangeCredentialUnavailableException(); }
                    using (password)
                    {
                        if (password is null || password.Length is 0 or > MaximumPasswordLength)
                            throw new ConnectionExchangeCredentialUnavailableException();
                        byte[] bytes;
                        try { bytes = SecretBytes(password, MaximumPasswordLength); }
                        catch (InvalidDataException) { throw new ConnectionExchangeCredentialUnavailableException(); }
                        try { writer.WriteBase64String("password", bytes); }
                        finally { CryptographicOperations.ZeroMemory(bytes); }
                    }
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (!encrypted) return payload.Written.ToArray();
        byte[] salt = RandomNumberGenerator.GetBytes(16), nonce = RandomNumberGenerator.GetBytes(12);
        byte[] ciphertext = new byte[payload.Written.Length], tag = new byte[16];
        byte[] key = Derive(passphrase!, salt, creating: true);
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, payload.Written, ciphertext, tag, Aad);
        }
        finally { CryptographicOperations.ZeroMemory(key); }

        using var envelope = new BoundedBuffer();
        using (var writer = new Utf8JsonWriter(envelope))
        {
            writer.WriteStartObject();
            Header(writer, true);
            writer.WriteString("kdf", Kdf);
            writer.WriteNumber("iterations", Iterations);
            writer.WriteString("cipher", Cipher);
            writer.WriteBase64String("salt", salt);
            writer.WriteBase64String("nonce", nonce);
            writer.WriteBase64String("tag", tag);
            writer.WriteBase64String("ciphertext", ciphertext);
            writer.WriteEndObject();
        }
        return envelope.Written.ToArray();
    }

    private static void Header(Utf8JsonWriter writer, bool encrypted)
    {
        writer.WriteString("format", Format);
        writer.WriteNumber("version", Version);
        writer.WriteBoolean("encrypted", encrypted);
    }

    private static InvalidDataException Invalid() => new("Invalid or unsupported connection exchange file.");

    private static JsonDocument Parse(ReadOnlyMemory<byte> file)
    {
        if (file.Length is 0 or > MaximumFileBytes) throw Invalid();
        try
        {
            _ = Utf8.GetCharCount(file.Span);
            return JsonDocument.Parse(file, ParseOptions);
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException) { throw Invalid(); }
    }

    private static bool ValidateEnvelope(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("encrypted", out var flag) ||
            flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid();
        bool encrypted = flag.GetBoolean();
        ExactProperties(root, encrypted
            ? ["format", "version", "encrypted", "kdf", "iterations", "cipher", "salt", "nonce", "tag", "ciphertext"]
            : ["format", "version", "encrypted", "connections"], []);
        if (RequiredText(root, "format") != Format || Number(root, "version") != Version) throw Invalid();
        if (encrypted && (RequiredText(root, "kdf") != Kdf || Number(root, "iterations") != Iterations ||
            RequiredText(root, "cipher") != Cipher)) throw Invalid();
        if (!encrypted && root.GetProperty("connections").ValueKind != JsonValueKind.Array) throw Invalid();
        return encrypted;
    }

    private static ExchangeDocument ReadConnections(JsonElement root, bool encrypted)
    {
        var array = root.GetProperty("connections");
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() is 0 or > MaximumConnections) throw Invalid();
        var entries = new List<ExchangeConnection>(array.GetArrayLength());
        try
        {
            foreach (var item in array.EnumerateArray())
            {
                ExactProperties(item, ["name", "host", "port", "group", "favorite", "username", "quality", "compression", "viewOnly"],
                    encrypted ? ["password"] : []);
                string name = RequiredText(item, "name"), host = RequiredText(item, "host");
                int port = Number(item, "port");
                string? group = OptionalText(item, "group"), username = OptionalText(item, "username");
                int? quality = OptionalNumber(item, "quality"), compression = OptionalNumber(item, "compression");
                bool favorite = Boolean(item, "favorite");
                bool? viewOnly = item.GetProperty("viewOnly").ValueKind == JsonValueKind.Null ? null : Boolean(item, "viewOnly");
                ValidateMetadata(name, host, port, group, username, quality, compression);
                SecureString? password = null;
                if (item.TryGetProperty("password", out _))
                {
                    byte[] encoded = Bytes(item, "password", 1, MaximumPasswordLength * 4);
                    try { password = DecodePassword(encoded); }
                    finally { CryptographicOperations.ZeroMemory(encoded); }
                }
                entries.Add(new(name, host, port, group, favorite, username, quality, compression, viewOnly, password));
            }
            return new ExchangeDocument(entries.AsReadOnly(), encrypted);
        }
        catch
        {
            foreach (var entry in entries) entry.Password?.Dispose();
            throw;
        }
    }

    private static bool WellFormed(string text)
    {
        if (text.Length > MaximumTextLength || text.Contains('\0')) return false;
        try { _ = Utf8.GetByteCount(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    public static bool IsValidName(string? text) => text is not null && WellFormed(text) &&
        !string.IsNullOrWhiteSpace(text) && text == text.Trim() && !text.Any(char.IsControl);

    private static void ValidateMetadata(string name, string host, int port, string? group,
        string? username, int? quality, int? compression)
    {
        if (!IsValidName(name) || !WellFormed(host) || !ConnectionProfile.ValidHost(host) || port is < 1 or > 65535 ||
            group is not null && (!IsValidName(group) || new[] { Catalogue.All, Catalogue.Favorites, Catalogue.Ungrouped }
                .Contains(group, StringComparer.OrdinalIgnoreCase)) ||
            username is not null && !WellFormed(username) ||
            quality is < 0 or > 9 || compression is < 0 or > 9) throw Invalid();
    }

    // Detect duplicates explicitly: GetProperty alone would choose the last spelling.
    private static void ExactProperties(JsonElement item, string[] required, string[] optional)
    {
        if (item.ValueKind != JsonValueKind.Object) throw Invalid();
        var requiredSet = new HashSet<string>(required, StringComparer.Ordinal);
        var optionalSet = new HashSet<string>(optional, StringComparer.Ordinal);
        foreach (var property in item.EnumerateObject())
        {
            string name;
            try { name = property.Name; }
            catch (InvalidOperationException) { throw Invalid(); }
            if (!requiredSet.Remove(name) && !optionalSet.Remove(name)) throw Invalid();
        }
        if (requiredSet.Count != 0) throw Invalid();
    }

    private static string RequiredText(JsonElement node, string property)
        => OptionalText(node, property) ?? throw Invalid();
    private static string? OptionalText(JsonElement node, string property)
    {
        var value = node.GetProperty(property);
        try
        {
            return value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => value.GetString(),
                _ => throw Invalid()
            };
        }
        catch (InvalidOperationException) { throw Invalid(); }
    }

    private static int Number(JsonElement node, string property) => OptionalNumber(node, property) ?? throw Invalid();
    private static int? OptionalNumber(JsonElement node, string property)
    {
        var value = node.GetProperty(property);
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number)) throw Invalid();
        return number;
    }
    private static bool Boolean(JsonElement node, string property)
        => node.GetProperty(property).ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid()
        };

    private static byte[] Bytes(JsonElement node, string property, int minimum, int maximum)
    {
        var value = node.GetProperty(property);
        if (value.ValueKind != JsonValueKind.String) throw Invalid();
        byte[]? bytes;
        try { if (!value.TryGetBytesFromBase64(out bytes) || bytes is null) throw Invalid(); }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException) { throw Invalid(); }
        if (bytes.Length < minimum || bytes.Length > maximum)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw Invalid();
        }
        return bytes;
    }

    private static byte[] Derive(SecureString passphrase, byte[] salt, bool creating)
    {
        if (passphrase.Length < (creating ? MinimumPassphraseLength : 1) ||
            passphrase.Length > MaximumPassphraseLength) throw Invalid();
        byte[] password = SecretBytes(passphrase, MaximumPassphraseLength);
        try { return Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32); }
        finally { CryptographicOperations.ZeroMemory(password); }
    }

    private static byte[] SecretBytes(SecureString secret, int limit)
    {
        if (secret.Length is 0 || secret.Length > limit) throw Invalid();
        char[] chars = new char[secret.Length];
        var pointer = Marshal.SecureStringToBSTR(secret);
        try
        {
            Marshal.Copy(pointer, chars, 0, chars.Length);
            if (chars.Contains('\0')) throw Invalid();
            try { return Utf8.GetBytes(chars); }
            catch (EncoderFallbackException) { throw Invalid(); }
        }
        finally
        {
            Array.Clear(chars);
            Marshal.ZeroFreeBSTR(pointer);
        }
    }

    private static SecureString DecodePassword(byte[] bytes)
    {
        char[] chars;
        try { chars = Utf8.GetChars(bytes); }
        catch (DecoderFallbackException) { throw Invalid(); }
        try
        {
            if (chars.Length is 0 or > MaximumPasswordLength || chars.Contains('\0')) throw Invalid();
            var result = new SecureString();
            try
            {
                foreach (char c in chars) result.AppendChar(c);
                result.MakeReadOnly();
                return result;
            }
            catch { result.Dispose(); throw; }
        }
        finally { Array.Clear(chars); }
    }

    private sealed class BoundedBuffer : IBufferWriter<byte>, IDisposable
    {
        private readonly byte[] bytes = new byte[MaximumFileBytes];
        private int used;
        public ReadOnlySpan<byte> Written => bytes.AsSpan(0, used);

        public void Advance(int count)
        {
            if (count < 0 || count > bytes.Length - used) throw Invalid();
            used += count;
        }
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            if (sizeHint < 0 || Math.Max(1, sizeHint) > bytes.Length - used) throw Invalid();
            return bytes.AsMemory(used);
        }
        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
        public void Dispose() => CryptographicOperations.ZeroMemory(bytes);
    }
}
