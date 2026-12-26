using System.Security.Cryptography;
using System.Text.Json;
using VncHarbor.Core;

namespace VncHarbor.App;

internal static class ConnectionAccount
{
    // The same fields and exact comparison as ConnectionProfile.SameAccount.
    public static string Digest(ConnectionProfile profile) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { profile.Host, profile.Port, profile.Username })));
}
