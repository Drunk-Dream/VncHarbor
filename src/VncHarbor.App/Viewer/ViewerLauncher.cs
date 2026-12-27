using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using VncHarbor.Core;

namespace VncHarbor.App;

internal sealed record ViewerLaunch(Process? Process, string? Notice = null, string? Image = null,
    DiagnosticStatus Outcome = DiagnosticStatus.Unavailable);

internal sealed class ViewerLauncher(ViewerInstallation installation, ICredentialStore vault, LocalDiagnostics? diagnostics = null)
{
    public const string Missing = "TigerVNC Viewer x64 not found or not recognized. Open Settings → TigerVNC Viewer to detect, select or download it.";

    public async Task<ViewerLaunch> StartAsync(ConnectionProfile profile, CancellationToken cancellation)
    {
        IReadOnlyList<string> arguments;
        try { arguments = TigerVncArguments.Build(profile); }
        catch (ArgumentException) { return new(null, "Edit the address or advanced settings before opening TigerVNC.", Outcome: DiagnosticStatus.Rejected); }

        var choice = installation.ManualPath();
        using var image = await Task.Run(() => installation.Resolve(choice), cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (image is null) return new(null, choice == ViewerInstallation.ManagedSelection
            ? "Managed TigerVNC Viewer missing or failed integrity verification. Open Settings to remove and download again or select another Viewer."
            : Missing);

        var info = new ProcessStartInfo(image.FileName)
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        string? securityTypes = null;
        if (profile.RememberPassword && image.SupportsAutomaticPassword &&
            TryConfiguredSecurityTypes(out var configured))
            securityTypes = TigerVncArguments.AutomaticSecurityTypes(image.ParsedVersion, configured);
        var launch = StartChild(info, profile, vault, securityTypes);
        if (profile.RememberPassword)
            diagnostics?.WriteOutcome(launch.Notice == null ? DiagnosticLevel.Info : DiagnosticLevel.Warning,
                DiagnosticEvent.CredentialHandoff, launch.Notice == null ? DiagnosticStatus.Succeeded : DiagnosticStatus.Unavailable);
        return launch;
    }

    // Production callers hold the recognized image open. The isolated smoke harness
    // uses its own executable with synthetic profiles and a separate test vault.
    internal static ViewerLaunch StartChild(ProcessStartInfo info, ConnectionProfile profile, ICredentialStore vault,
        string? automaticSecurityTypes = null)
    {
        const string password = "VNC_PASSWORD", username = "VNC_USERNAME";
        info.Environment.Remove(password);
        info.Environment.Remove(username);
        var notice = profile.RememberPassword ? ICredentialStore.ManualFallback : null;
        if (profile.RememberPassword && automaticSecurityTypes is null)
            notice = "Automatic sign-in is unavailable with this Viewer or security configuration. Enter the credentials in TigerVNC.";
        try
        {
            if (profile.RememberPassword && automaticSecurityTypes is not null)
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
                            // Override the accepted security types only when handing off secrets.
                            // Leave the endpoint as the final argument; the manual path
                            // leaves the user's original Viewer settings unchanged.
                            info.ArgumentList.Insert(info.ArgumentList.Count - 1, $"-SecurityTypes={automaticSecurityTypes}");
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

    // TigerVNC loads SecurityTypes from the current user's Viewer settings.
    // Null means the value is absent and official defaults may be used.
    private static bool TryConfiguredSecurityTypes(out string? configured)
    {
        configured = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\TigerVNC\vncviewer");
            var value = key?.GetValue("SecurityTypes", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is null) return true;
            if (value is not string text) return false;
            configured = text;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            return false;
        }
    }

    private static bool SafeForCrt(string value) => value.All(c => c is > '\0' and <= '\x7f');

    private static SecureString? Read(ConnectionProfile profile, ICredentialStore vault)
    {
        try { return vault.ReadPassword(profile); }
        catch (Exception) { return null; }
    }
}
