using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

public partial class AboutSettingsPage : UserControl
{
    private string? dataDirectory;
    private readonly SettingsText text;
    private static readonly Assembly ProductAssembly = typeof(App).Assembly;

    internal static string NameFromBuild =>
        ProductAssembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ??
        ProductAssembly.GetName().Name ?? "VncHarbor";
    internal static string VersionFromBuild =>
        (ProductAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
         ProductAssembly.GetName().Version?.ToString() ?? "").Split('+')[0];

    // The smoke test intercepts only the shell handoff, while the actual
    // controls, directory checks, error handling and application metadata run.
    internal Action<ProcessStartInfo> Launch { get; set; } = info =>
    {
        using var process = Process.Start(info);
    };

    public AboutSettingsPage()
    {
        InitializeComponent();
        ProductName.Text = NameFromBuild;
        text = new SettingsText(this);
        text.Set(ProductVersion, TextBlock.TextProperty, () => Loc.Format("Settings_Version", VersionFromBuild));
        Configure(null);
    }

    internal void Configure(string? directory)
    {
        dataDirectory = directory;
        LogsButton.IsEnabled = directory != null;
    }

    private void OpenProjectLink(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        // Only fixed official project destinations declared by this page.
        if (e.Uri.AbsoluteUri is not ("https://github.com/Drunk-Dream/VncHarbor" or
            "https://github.com/Drunk-Dream/VncHarbor/releases" or
            "https://github.com/Drunk-Dream/VncHarbor/issues")) return;
        TryOpen(ProjectFeedback, "Settings_LinkFailed",
            () => Launch(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }));
    }

    private void OpenLicense(object sender, RoutedEventArgs e)
    {
        TryOpen(LicenseFeedback, "Settings_LicenseFailed", () =>
        {
            string path = Path.Combine(AppContext.BaseDirectory, "LICENSE");
            if (!File.Exists(path)) throw new FileNotFoundException();
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = true };
            info.ArgumentList.Add(path);
            Launch(info);
        });
    }

    private void OpenNotices(object sender, RoutedEventArgs e)
    {
        TryOpen(LicenseFeedback, "Settings_NoticesFailed", () =>
        {
            string path = Path.Combine(AppContext.BaseDirectory, "notices");
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException();
            Launch(new ProcessStartInfo(path) { UseShellExecute = true });
        });
    }

    private void OpenLogs(object sender, RoutedEventArgs e)
    {
        if (dataDirectory == null) return;
        TryOpen(LogsFeedback, "Settings_LogsFailed", () =>
        {
            string path = Path.Combine(dataDirectory, "logs");
            Directory.CreateDirectory(path);
            Launch(new ProcessStartInfo(path) { UseShellExecute = true });
        });
    }

    private void Clear(TextBlock feedback)
    {
        text.Set(feedback, TextBlock.TextProperty, () => "");
        feedback.Visibility = Visibility.Collapsed;
    }

    private void TryOpen(TextBlock feedback, string error, Action action)
    {
        try
        {
            action();
            Clear(feedback);
        }
        catch (Exception)
        {
            text.Set(feedback, TextBlock.TextProperty, () => Loc.Get(error));
            feedback.Visibility = Visibility.Visible;
        }
    }
}
