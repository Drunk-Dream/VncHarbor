using VncHarbor.Core;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace VncHarbor.App;

public partial class App : Application
{
    private ShellViewModel? viewModel;
    private ViewerSessions? sessions;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() == "--smoke-viewer")
        {
            ViewerSmoke.Child(this, e.Args[1..]);
            return;
        }
        var smokeTest = Array.IndexOf(e.Args, "--smoke-test") >= 0;
        var single = Array.IndexOf(e.Args, "--screenshot");
        var gallery = Array.IndexOf(e.Args, "--screenshot-dir");
        if (smokeTest && (single == e.Args.Length - 1 && single >= 0 || gallery == e.Args.Length - 1 && gallery >= 0))
        {
            Console.Error.WriteLine("Screenshot options require an output path.");
            Shutdown(2); return;
        }
        var screenshot = smokeTest && single >= 0 ? e.Args[single + 1] : null;
        var directory = smokeTest && gallery >= 0 ? e.Args[gallery + 1] : null;
        var preview = Array.IndexOf(e.Args, "--preview-data") >= 0;
        ShellViewModel model;
        try
        {
            if (smokeTest || preview) model = new ShellViewModel();
            else
            {
                var directoryPath = AppPaths.DataDirectory;
                var vault = new WindowsCredentialStore();
                var installation = new ViewerInstallation(directoryPath);
                var previews = new PreviewStore(directoryPath);
                sessions = new ViewerSessions(new ViewerLauncher(installation, vault).StartAsync, directoryPath, previews: previews);
                model = new ShellViewModel(new JsonConnectionRepository(directoryPath, vault), sessions,
                    previews: previews, installation: installation);
                sessions.Recover(model.Items.Select(t => t.Profile.Id).ToArray());
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            MessageBox.Show("The local application data directory is unavailable.", "VncHarbor");
            Shutdown(1);
            return;
        }
        if (preview) model.SetPreview(PreviewFixtures.Create());
        viewModel = model;
        var window = new MainWindow { DataContext = model };
        ApplyTheme();
        model.PropertyChanged += ModelChanged;
        SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
        MainWindow = window;
        if (smokeTest)
        {
            // Leave exit-code control with the smoke routine rather than the window close.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                try
                {
                    ShellSmoke.Run(window, model, screenshot, directory);
                    ViewerSmoke.Run(window, model, directory);
                    PreviewSmoke.Run();
                    PreviewUiSmoke.Run(window, model, directory);
                    Shutdown(0);
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); Trace.TraceError(ex.ToString()); Shutdown(1); }
            }));
        }

        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged;
        if (viewModel is not null)
            viewModel.PropertyChanged -= ModelChanged;
        sessions?.Dispose();
        base.OnExit(e);
    }

    private void ModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.Theme))
            ApplyTheme();
    }

    private void SystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (viewModel?.Theme == ShellViewModel.SystemTheme) ApplyTheme();
            });
    }

    private void ApplyTheme()
    {
        var dark = viewModel?.Theme switch
        {
            ShellViewModel.DarkTheme => true,
            ShellViewModel.LightTheme => false,
            _ => ThemePalette.SystemPrefersDark(),
        };
        ThemePalette.Apply(Resources, dark);
    }
}
