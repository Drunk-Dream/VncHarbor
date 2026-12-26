using System.Globalization;

namespace VncHarbor.Core;

public static class TigerVncArguments
{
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
