using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using VncHarbor.Core;

namespace VncHarbor.App;

internal sealed record ViewerLaunch(Process? Process, string? Notice = null, string? Image = null);

internal sealed class ViewerLauncher(ViewerInstallation installation, ICredentialStore vault)
{
    public const string Missing = "TigerVNC Viewer 1.16.2 x64 not found or unverified. Open Settings → TigerVNC Viewer to detect or select it.";

    public async Task<ViewerLaunch> StartAsync(ConnectionProfile profile, CancellationToken cancellation)
    {
        IReadOnlyList<string> arguments;
        try { arguments = TigerVncArguments.Build(profile); }
        catch (ArgumentException) { return new(null, "Edit the address or advanced settings before opening TigerVNC."); }

        using var image = await Task.Run(() => ViewerInstallation.Find(installation.ManualPath()), cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (image is null) return new(null, Missing);

        var info = new ProcessStartInfo(image.FileName)
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return StartChild(info, profile, vault);
    }

    // Production callers hold the verified image open. The isolated smoke harness
    // uses its own executable with synthetic profiles and a separate test vault.
    internal static ViewerLaunch StartChild(ProcessStartInfo info, ConnectionProfile profile, ICredentialStore vault)
    {
        const string password = "VNC_PASSWORD", username = "VNC_USERNAME";
        info.Environment.Remove(password);
        info.Environment.Remove(username);
        var notice = profile.RememberPassword ? ICredentialStore.ManualFallback : null;
        try
        {
            if (profile.RememberPassword)
            {
                using var secret = Read(profile, vault);
                if (secret is { Length: > 0 })
                {
                    var buffer = Marshal.SecureStringToBSTR(secret);
                    try
                    {
                        var value = Marshal.PtrToStringBSTR(buffer);
                        // The Windows build uses narrow CRT getenv(). Avoid lossy conversion.
                        if (SafeForCrt(value) && SafeForCrt(profile.Username ?? ""))
                        {
                            info.Environment[password] = value;
                            if (!string.IsNullOrWhiteSpace(profile.Username)) info.Environment[username] = profile.Username;
                            notice = null;
                        }
                    }
                    finally { Marshal.ZeroFreeBSTR(buffer); }
                }
            }
            return new(Process.Start(info) ?? throw new InvalidOperationException(), notice, info.FileName);
        }
        finally
        {
            // Process.StartInfo otherwise keeps references for the life of the session.
            info.Environment.Remove(password);
            info.Environment.Remove(username);
        }
    }

    private static bool SafeForCrt(string value) => value.All(c => c is > '\0' and <= '\x7f');

    private static SecureString? Read(ConnectionProfile profile, ICredentialStore vault)
    {
        try { return vault.ReadPassword(profile); }
        catch (Exception) { return null; }
    }
}
