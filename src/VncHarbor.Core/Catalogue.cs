using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;

namespace VncHarbor.Core;

public sealed record ConnectionGroup(Guid Id, string Name);

/// <summary>Only non-secret metadata. CredentialId is an opaque reference scoped to Id.</summary>
public sealed record ConnectionProfile(
    Guid Id, string Name, string Host, int Port = 5900, Guid? GroupId = null,
    bool IsFavorite = false, string? Username = null, int? Quality = null,
    int? Compression = null, bool? ViewOnly = null, Guid? CredentialId = null,
    bool RememberPassword = false, DateTimeOffset? LastConnected = null,
    DateTimeOffset? ThumbnailTime = null)
{
    public bool SameAccount(ConnectionProfile other) =>
        Host == other.Host && Port == other.Port && Username == other.Username;

    public ConnectionProfile Duplicate() => new(Guid.NewGuid(), Name + " (copy)", Host, Port,
        GroupId, IsFavorite, Username, Quality, Compression, ViewOnly);

    // Human-readable endpoint only. A Viewer argument needs host::port, not host:display.
    [JsonIgnore]
    public string Address => Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    public static bool ValidHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) || host.IndexOfAny(['[', ']', '%', '/']) >= 0)
            return false;
        if (host.Contains(':'))
            return IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6;

        // IPAddress.TryParse alone also accepts abbreviated, octal and hexadecimal forms.
        if (host.All(c => char.IsAsciiDigit(c) || c == '.') || IPAddress.TryParse(host, out _))
        {
            var parts = host.Split('.');
            return parts.Length == 4 && parts.All(p => p.Length is >= 1 and <= 3 &&
                (p.Length == 1 || p[0] != '0') && p.All(char.IsAsciiDigit) &&
                byte.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _));
        }

        try
        {
            var dns = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host);
            if (dns.EndsWith('.')) dns = dns[..^1];
            return dns.Length <= 253 && dns.Split('.').All(label => label.Length is >= 1 and <= 63 &&
                label[0] != '-' && label[^1] != '-' && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
        }
        catch (ArgumentException) { return false; }
    }
}

public enum CatalogueValidationIssue
{
    MissingData, InvalidGroupId, GroupNameRequired, GroupNameReservedOrInUse, InvalidConnectionId, ConnectionNameRequired, ConnectionNameInUse, InvalidHost, InvalidPort, UnknownGroup, InvalidAdvancedSettings, InvalidCredentialReference
}

public sealed record Catalogue(int Version, IReadOnlyList<ConnectionGroup> Groups,
    IReadOnlyList<ConnectionProfile> Connections)
{
    public static Catalogue Empty { get; } = new(1, [], []);
    public const string All = "All connections", Favorites = "Favorites", Ungrouped = "Ungrouped";

    public Catalogue WithConnection(ConnectionProfile profile) => this with
    {
        Connections = Connections.Where(c => c.Id != profile.Id).Append(profile).ToArray()
    };

    public Catalogue WithoutGroup(Guid id) => this with
    {
        Groups = Groups.Where(g => g.Id != id).ToArray(),
        Connections = Connections.Select(c => c.GroupId == id ? c with { GroupId = null } : c).ToArray()
    };

    public string? ValidationError() => ValidationIssue() switch
    {
        CatalogueValidationIssue.MissingData => "Missing catalogue data.",
        CatalogueValidationIssue.InvalidGroupId => "Invalid group ID.",
        CatalogueValidationIssue.GroupNameRequired => "Enter a group name.",
        CatalogueValidationIssue.GroupNameReservedOrInUse => "That group name is reserved or already in use.",
        CatalogueValidationIssue.InvalidConnectionId => "Invalid connection ID.",
        CatalogueValidationIssue.ConnectionNameRequired => "Enter a connection name.",
        CatalogueValidationIssue.ConnectionNameInUse => "That connection name is already in use.",
        CatalogueValidationIssue.InvalidHost => "Enter a hostname, IPv4 or bare IPv6 address without a port.",
        CatalogueValidationIssue.InvalidPort => "Enter a port from 1 to 65535.",
        CatalogueValidationIssue.UnknownGroup => "Unknown group.",
        CatalogueValidationIssue.InvalidAdvancedSettings => "Invalid advanced settings.",
        CatalogueValidationIssue.InvalidCredentialReference => "Invalid credential reference.",
        _ => null
    };

    public CatalogueValidationIssue? ValidationIssue()
    {
        if (Groups is null || Connections is null) return CatalogueValidationIssue.MissingData;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { All, Favorites, Ungrouped };
        var groups = new HashSet<Guid>();
        foreach (var group in Groups)
        {
            if (group is null || group.Id == Guid.Empty || !groups.Add(group.Id)) return CatalogueValidationIssue.InvalidGroupId;
            if (!ValidName(group.Name)) return CatalogueValidationIssue.GroupNameRequired;
            if (!names.Add(group.Name)) return CatalogueValidationIssue.GroupNameReservedOrInUse;
        }

        names.Clear();
        var ids = new HashSet<Guid>();
        foreach (var entry in Connections)
        {
            if (entry is null || entry.Id == Guid.Empty || !ids.Add(entry.Id)) return CatalogueValidationIssue.InvalidConnectionId;
            if (!ValidName(entry.Name)) return CatalogueValidationIssue.ConnectionNameRequired;
            if (!names.Add(entry.Name)) return CatalogueValidationIssue.ConnectionNameInUse;
            if (!ConnectionProfile.ValidHost(entry.Host)) return CatalogueValidationIssue.InvalidHost;
            if (entry.Port is < 1 or > 65535) return CatalogueValidationIssue.InvalidPort;
            if (entry.GroupId is Guid group && !groups.Contains(group)) return CatalogueValidationIssue.UnknownGroup;
            if (entry.Quality is < 0 or > 9 || entry.Compression is < 0 or > 9) return CatalogueValidationIssue.InvalidAdvancedSettings;
            if (entry.RememberPassword != entry.CredentialId.HasValue || entry.CredentialId == Guid.Empty)
                return CatalogueValidationIssue.InvalidCredentialReference;
        }
        return null;
    }

    private static bool ValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name == name.Trim() && !name.Any(char.IsControl);
}
