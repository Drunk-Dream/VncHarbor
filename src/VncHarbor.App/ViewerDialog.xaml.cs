using System.Windows;
using Microsoft.Win32;

namespace VncHarbor.App;

public partial class ViewerDialog : Window
{
    private readonly ViewerInstallation installation;
    private string manual = "";

    internal ViewerDialog(ViewerInstallation installation)
    {
        InitializeComponent();
        this.installation = installation;
        Loaded += async (_, _) =>
        {
            try { await CheckAsync(installation.ManualPath()); }
            catch (Exception) { Feedback.Text = "Cannot read Viewer settings. Choose a Viewer or try auto-detection."; }
        };
    }

    private async void Detect(object sender, RoutedEventArgs e) => await CheckAsync("", explicitAutomatic: true);

    private async void Browse(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Choose TigerVNC Viewer", Filter = "Viewer executable (*.exe)|*.exe" };
        if (picker.ShowDialog(this) == true) await CheckAsync(picker.FileName);
        else Feedback.Text = "Selection canceled. The previous choice is unchanged.";
    }

    internal async Task CheckAsync(string path, bool explicitAutomatic = false)
    {
        SaveButton.IsEnabled = BrowseButton.IsEnabled = DetectButton.IsEnabled = false;
        Location.Text = path;
        Feedback.Text = "Checking Viewer…";
        try
        {
            using var image = await Task.Run(() => ViewerInstallation.Find(path));
            if (image == null)
            {
                if (explicitAutomatic && path.Length == 0)
                {
                    // Clearing a stale manual preference does not need a Viewer to
                    // be installed today. Executable recognition runs again at launch.
                    manual = "";
                    Feedback.Text = "No TigerVNC Viewer found. Save to auto-detect on future launches.";
                    SaveButton.IsEnabled = true;
                }
                else Feedback.Text = path.Length == 0
                    ? "No TigerVNC Viewer found. Browse to the Viewer executable."
                    : "This file is not recognized as TigerVNC Viewer. Browse to the correct executable or use auto-detect.";
                return;
            }
            manual = path;
            Location.Text = image.FileName;
            var mode = path.Length == 0 ? $"Detected · {image.Source}" : "Selected";
            var version = string.IsNullOrWhiteSpace(image.Version) ? "Version unavailable" : $"Version {image.Version}";
            var authentication = image.SupportsAutomaticPassword
                ? "Saved-password integration available."
                : "Use manual authentication with this version.";
            Feedback.Text = $"{mode} · TigerVNC · {version}\n" +
                (path.Length == 0 ? "Auto-detect on launch. " : "") + authentication;
            SaveButton.IsEnabled = true;
        }
        catch (Exception)
        {
            if (explicitAutomatic && path.Length == 0)
            {
                manual = "";
                Feedback.Text = "Could not check for a Viewer. Save to auto-detect on future launches.";
                SaveButton.IsEnabled = true;
            }
            else Feedback.Text = "Could not check the Viewer. Check file permissions and try again.";
        }
        finally
        {
            BrowseButton.IsEnabled = DetectButton.IsEnabled = true;
            if (IsVisible && !IsKeyboardFocusWithin) BrowseButton.Focus();
        }
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        try { installation.Save(manual); }
        catch (Exception)
        {
            Feedback.Text = "Could not save Viewer settings. Check permissions and try again.";
            SaveButton.Focus();
            return;
        }
        DialogResult = true;
    }
}
