using VncHarbor.Core;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace VncHarbor.App;

public partial class App : Application
{
    private ShellViewModel? viewModel;
    private ViewerSessions? sessions;
    private SingleInstance? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() == "--smoke-instance" && e.Args.Length == 2)
        {
            Shutdown(InstanceSmoke.Child(e.Args[1]));
            return;
        }
        if (e.Args.FirstOrDefault() == "--smoke-viewer")
        {
            ViewerSmoke.Child(this, e.Args[1..]);
            return;
        }
        var smokeTest = Array.IndexOf(e.Args, "--smoke-test") >= 0;
        var single = Array.IndexOf(e.Args, "--screenshot");
        var gallery = Array.IndexOf(e.Args, "--screenshot-dir");
        var selection = Array.IndexOf(e.Args, "--screenshot-select");
        if (smokeTest && (selection == e.Args.Length - 1 && selection >= 0 || single == e.Args.Length - 1 && single >= 0 || gallery == e.Args.Length - 1 && gallery >= 0))
        {
            Console.Error.WriteLine("Screenshot options require an output path.");
            Shutdown(2); return;
        }
        var screenshot = smokeTest && single >= 0 ? e.Args[single + 1] : null;
        var directory = smokeTest && gallery >= 0 ? e.Args[gallery + 1] : null;
        SmokeScreenshots? screenshots = null;
        if (smokeTest)
        {
            try { screenshots = new SmokeScreenshots(directory, selection >= 0 ? e.Args[selection + 1] : null); }
            catch (ArgumentException ex) { Console.Error.WriteLine(ex.Message); Shutdown(2); return; }
        }
        var preview = Array.IndexOf(e.Args, "--preview-data") >= 0;
        ShellViewModel model;
        try
        {
            if (smokeTest || preview) model = new ShellViewModel();
            else
            {
                var directoryPath = AppPaths.DataDirectory;
                instance = SingleInstance.TryAcquire(directoryPath);
                if (instance == null)
                {
                    if (!SingleInstance.RequestActivation(directoryPath))
                        MessageBox.Show("VncHarbor is already running. Restore it from the taskbar or its Windows session.", "VncHarbor");
                    Shutdown(0);
                    return;
                }
                var vault = new WindowsCredentialStore();
                var installation = new ViewerInstallation(directoryPath);
                var previews = new PreviewStore(directoryPath);
                sessions = new ViewerSessions(new ViewerLauncher(installation, vault).StartAsync, directoryPath, previews: previews);
                model = new ShellViewModel(new JsonConnectionRepository(directoryPath, vault), sessions,
                    previews: previews, installation: installation);
                sessions.Recover(model.Items.Select(t => t.Profile).ToArray());
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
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
        instance?.Listen(() => Dispatcher.Invoke(() => ActivateManager(window)));
        if (smokeTest)
        {
            // Leave exit-code control with the smoke routine rather than the window close.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                try
                {
                    ShellSmoke.Run(window, model, screenshot, screenshots!);
                    ViewerSmoke.Run(window, model, screenshots!);
                    PreviewSmoke.Run();
                    InstanceSmoke.Run();
                    PreviewUiSmoke.Run(window, model, screenshots!);
                    screenshots!.Complete();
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
        instance?.Dispose();
        base.OnExit(e);
    }

    // Shared activation entry point for duplicate launches; the tray mode
    // can reuse this when it is implemented.
    private static bool ActivateManager(Window window)
    {
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        return window.Activate();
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
