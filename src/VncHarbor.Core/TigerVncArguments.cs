using System.Globalization;

namespace VncHarbor.Core;

public static class TigerVncArguments
{
    // UserDialog.cxx exposes VNC_PASSWORD/VNC_USERNAME in the documented
    // 1.13.1+ releases. Older or unparseable versions use manual authentication.
    public static bool SupportsAutomaticPassword(Version? version) => version >= new Version(1, 13, 1);

    private static readonly string[] KnownSecurityTypes =
    [
        "None", "VncAuth", "Plain", "TLSNone", "TLSVnc", "TLSPlain",
        "X509None", "X509Vnc", "X509Plain", "RA2", "RA2ne", "RA2_256",
        "RA2ne_256", "DH", "MSLogonII"
    ];

    // Narrow the configured choices, never add methods to a user's explicit list.
    // For absent settings use the documented stock Viewer policy: older releases
    // prioritize X509/TLS, and 1.16+ use the current common method set.
    public static string? AutomaticSecurityTypes(Version? viewerVersion, string? configured)
    {
        if (!SupportsAutomaticPassword(viewerVersion)) return null;

        string[] defaults = viewerVersion! >= new Version(1, 16)
            ? KnownSecurityTypes
            : ("X509Plain,TLSPlain,X509Vnc,TLSVnc,X509None,TLSNone,RA2,RA2_256,RA2ne,RA2ne_256," +
                (viewerVersion >= new Version(1, 14) ? "DH,MSLogonII," : "") + "VncAuth,None").Split(',');
        var chosen = configured is null ? defaults : configured.Split(',');
        var allowed = new List<string>();
        foreach (var token in chosen)
        {
            var name = KnownSecurityTypes.FirstOrDefault(s => s.Equals(token.Trim(), StringComparison.OrdinalIgnoreCase));
            if (name is null || (viewerVersion < new Version(1, 14) && name is ("DH" or "MSLogonII")))
                return null; // invalid/incompatible setting: defer authentication to Viewer
            if (name is "Plain" or "TLSPlain") continue; // cleartext or unauthenticated TLS password
            if (!allowed.Contains(name)) allowed.Add(name);
        }

        // A no-auth-only preference never needs an automatic password either.
        return allowed.Any(s => s is not ("None" or "TLSNone" or "X509None"))
            ? string.Join(',', allowed) : null;
    }

    // v1.16.2: vncServerName is char[256]. Reject truncation before handing off credentials.
    public static string Endpoint(string host, int port)
    {
        if (!ConnectionProfile.ValidHost(host) || port is < 1 or > 65535)
            throw new ArgumentException("Check the host and TCP port.");
        var name = host.Contains(':') ? $"[{host}]" : new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host);
        var target = FormattableString.Invariant($"{name}::{port}");
        if (target.Length >= 256) throw new ArgumentException("The address is too long for TigerVNC.");
        return target;
    }

    public static IReadOnlyList<string> Build(ConnectionProfile profile)
    {
        var args = new List<string>();
        if (profile.Quality is < 0 or > 9 || profile.Compression is < 0 or > 9)
            throw new ArgumentException("Quality and compression must be between 0 and 9.");
        if (profile.Quality is int quality)
        {
            // CConn::updateQualityLevel overrides the chosen level under auto selection.
            args.Add("-AutoSelect=0");
            args.Add($"-QualityLevel={quality}");
        }
        if (profile.Compression is int compression)
        {
            args.Add("-CustomCompressLevel=1");
            args.Add($"-CompressLevel={compression}");
        }
        if (profile.ViewOnly is bool readOnly) args.Add(readOnly ? "-ViewOnly=1" : "-ViewOnly=0");
        args.Add(Endpoint(profile.Host, profile.Port));
        return args;
    }
}
