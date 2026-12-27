using VncHarbor.Core;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace VncHarbor.App;

public partial class App : Application
{
    private ApplicationPreferenceState? preferences;
    private ViewerSessions? sessions;
    private SingleInstance? instance;
    private LocalDiagnostics? diagnostics;
    private ManagerLifecycle? lifecycle;
    private LifecycleSmoke.ChildControl? smokeControl;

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
        // Isolated extracted-app lifecycle tests never touch the real catalogue.
        string? lifecycleTestDirectory = e.Args.Length == 2 && e.Args[0] == "--smoke-lifecycle" ? e.Args[1] : null;
        if (lifecycleTestDirectory != null &&
            (!Path.IsPathFullyQualified(lifecycleTestDirectory) ||
             !StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(Path.GetFullPath(lifecycleTestDirectory)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))) ||
             !Path.GetFileName(lifecycleTestDirectory).StartsWith("VncHarbor-lifecycle-", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("Lifecycle smoke requires an isolated temporary test directory.");
            Shutdown(2);
            return;
        }
        ApplicationSettings? applicationSettings = null;
        string? directoryPath = null;
        ShellViewModel model;
        try
        {
            if (smokeTest || preview) model = new ShellViewModel();
            else
            {
                try
                {
                    directoryPath = lifecycleTestDirectory ?? AppPaths.DataDirectory;
                    AppPaths.EnsureWritable(directoryPath);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
                {
                    ReportStartupError($"Cannot write to the portable data directory:\n{directoryPath ?? AppContext.BaseDirectory}\n\nExtract VncHarbor to a folder where your Windows user can create and modify files. Check the data directory and its permissions, then try again.");
                    return;
                }
                applicationSettings = new ApplicationSettings(directoryPath);
                instance = SingleInstance.TryAcquire(directoryPath);
                if (instance == null)
                {
                    if (!SingleInstance.RequestActivation(directoryPath))
                        MessageBox.Show("VncHarbor is already running. Restore it from the taskbar or system tray in its Windows session.", "VncHarbor");
                    Shutdown(0);
                    return;
                }
                diagnostics = new LocalDiagnostics(directoryPath);
                diagnostics.Write(DiagnosticLevel.Info, DiagnosticEvent.ApplicationStarted);
                var vault = new WindowsCredentialStore(diagnostics);
                var installation = new ViewerInstallation(directoryPath, diagnostics: diagnostics);
                var previews = new PreviewStore(directoryPath, diagnostics);
                sessions = new ViewerSessions(new ViewerLauncher(installation, vault, diagnostics).StartAsync, directoryPath, previews: previews, diagnostics: diagnostics);
                model = new ShellViewModel(new JsonConnectionRepository(directoryPath, vault), sessions,
                    previews: previews, installation: installation, preferences: new ApplicationPreferenceState(applicationSettings, diagnostics), diagnostics: diagnostics);
                sessions.Recover(model.Items.Select(t => t.Profile).ToArray());
                diagnostics.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ApplicationInitialization, DiagnosticStatus.Succeeded);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Error, DiagnosticEvent.ApplicationInitialization, DiagnosticStatus.Failed, ex);
            ReportStartupError($"VncHarbor could not initialize its local services.\n{directoryPath ?? AppContext.BaseDirectory}\n\nCheck the configuration files and permissions, then try again. ({ex.GetType().Name})");
            return;
        }
        if (preview) model.SetPreview(PreviewFixtures.Create());
        preferences = model.Preferences;
        if (preferences.LoadWarning is { } warning) model.ShowNotice((model.Notice + " " + warning).Trim());
        var window = new MainWindow { DataContext = model, DataDirectory = directoryPath };
        preferences.ApplyTheme();
        SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
        MainWindow = window;
        if (applicationSettings != null || preview && !smokeTest)
        {
            var manager = new ManagerLifecycle(window, preferences, model.ShowNotice);
            lifecycle = manager;
            instance?.Listen(() => Dispatcher.Invoke(manager.Restore));
            if (lifecycleTestDirectory != null)
                smokeControl = new LifecycleSmoke.ChildControl(lifecycleTestDirectory, Dispatcher, manager, preferences);
        }
        if (smokeTest)
        {
            // Leave exit-code control with the smoke routine rather than the window close.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            bool smokeStarted = false;
            window.ContentRendered += (_, _) =>
            {
                if (smokeStarted) return;
                smokeStarted = true;
                Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    try
                    {
                        IconSmoke.Run(window);
                        SettingsThemeSmoke.Run(window, model, screenshots!);
                        ShellSmoke.Run(window, model, screenshot, screenshots!);
                        ViewerSmoke.Run(window, model, screenshots!);
                        PreviewSmoke.Run();
                        LocalDiagnosticsSmoke.Run();
                        InstanceSmoke.Run();
                        LifecycleSmoke.Run(window, model, screenshots!);
                        PreviewUiSmoke.Run(window, model, screenshots!);
                        RealViewerSmoke.Run(window, model, screenshots!);
                        screenshots!.Complete();
                        Shutdown(0);
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex); Trace.TraceError(ex.ToString()); Shutdown(1); }
                }));
            };
        }

        window.Show();
    }

    private void ReportStartupError(string message)
    {
        Console.Error.WriteLine(message);
        MessageBox.Show(message, "VncHarbor", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged;
        smokeControl?.Dispose();
        lifecycle?.Dispose();
        sessions?.Dispose();
        diagnostics?.Write(DiagnosticLevel.Info, DiagnosticEvent.ApplicationStopped);
        instance?.Dispose();
        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (!e.Cancel) lifecycle?.AllowSessionEnding();
    }

    private void SystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (preferences?.Current.Theme == ApplicationPreferences.System) preferences.ApplyTheme();
            });
    }

}
