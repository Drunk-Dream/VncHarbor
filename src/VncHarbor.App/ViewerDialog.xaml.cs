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
                    // be installed today. Auto-detection is verified again at launch.
                    manual = "";
                    Feedback.Text = "No verified Viewer found. Save to auto-detect on future launches.";
                    SaveButton.IsEnabled = true;
                }
                else Feedback.Text = path.Length == 0
                    ? "No verified Viewer found. Choose the official x64 executable."
                    : "Cannot verify this file. Choose the official x64 Viewer or use auto-detect.";
                return;
            }
            manual = path;
            Location.Text = image.FileName;
            Feedback.Text = $"Verified · {image.Source}" + (path.Length == 0 ? " · Auto-detect on launch" : "");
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
