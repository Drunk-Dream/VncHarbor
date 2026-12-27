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
        var first = e.Args.FirstOrDefault();
        if (first == "--smoke-instance")
        {
            if (e.Args.Length != 2 || !SmokePaths.IsDirectory(e.Args[1], "VncHarbor-instance-"))
            { RejectSmoke(); return; }
            Shutdown(InstanceSmoke.Child(e.Args[1]));
            return;
        }
        if (first == "--smoke-viewer")
        {
            // Synthetic child only compares predetermined arguments and digest
            // values; it never opens an endpoint or interprets paths.
            ViewerSmoke.Child(this, e.Args[1..]);
            return;
        }
        var smokeTest = first == "--smoke-test";
        string? screenshot = null, directory = null, selection = null;
        SmokeScreenshots? screenshots = null;
        if (smokeTest)
        {
            if (!SmokePaths.WaitForJobGate() || !SmokePaths.TryScreenshotOptions(e.Args, out screenshot, out directory, out selection) ||
                !SmokePaths.FixturesValid())
            { RejectSmoke(); return; }
            try { screenshots = new SmokeScreenshots(directory, selection); }
            catch (ArgumentException ex) { Console.Error.WriteLine(ex.Message); Shutdown(2); return; }
        }
        var preview = first == "--preview-data" && e.Args.Length == 1;
        string? lifecycleTestDirectory = null;
        if (first == "--smoke-lifecycle")
        {
            if (e.Args.Length != 2 || !SmokePaths.IsDirectory(e.Args[1], "VncHarbor-lifecycle-"))
            { RejectSmoke(); return; }
            lifecycleTestDirectory = e.Args[1];
        }
        else if (!smokeTest && !preview && e.Args.Any(arg =>
            arg.StartsWith("--smoke", StringComparison.Ordinal) ||
            arg.StartsWith("--screenshot", StringComparison.Ordinal) || arg == "--preview-data"))
        { RejectSmoke(); return; }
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
                        RunSuite("TestPaths", SmokePaths.Run);
                        RunSuite("Icon", () => IconSmoke.Run(window));
                        RunSuite("SettingsTheme", () => SettingsThemeSmoke.Run(window, model, screenshots!));
                        RunSuite("Shell", () => ShellSmoke.Run(window, model, screenshot, screenshots!));
                        RunSuite("Viewer", () => ViewerSmoke.Run(window, model, screenshots!));
                        RunSuite("PreviewStorageCapture", PreviewSmoke.Run);
                        RunSuite("LocalDiagnostics", LocalDiagnosticsSmoke.Run);
                        RunSuite("SingleInstance", InstanceSmoke.Run);
                        RunSuite("Lifecycle", () => LifecycleSmoke.Run(window, model, screenshots!));
                        RunSuite("PreviewUi", () => PreviewUiSmoke.Run(window, model, screenshots!));
                        RunSuite("RealViewer", () => RealViewerSmoke.Run(window, model, screenshots!),
                            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VNCHARBOR_TEST_RFB_PORTS")));
                        RunSuite("ScreenshotInventory", () => screenshots!.Complete());
                        Shutdown(0);
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex); Shutdown(1); }
                }));
            };
        }

        window.Show();
    }

    private void RejectSmoke()
    {
        Console.Error.WriteLine("Test-only options require the specified isolated temporary directories, safe output paths and verified fixture files.");
        Shutdown(2);
    }

    private static void RunSuite(string name, Action run, bool skip = false)
    {
        if (skip)
        {
            Console.WriteLine($"SMOKE_SUITE {name} SKIP duration_ms=0 reason=fixture-unavailable");
            return;
        }
        var duration = Stopwatch.StartNew();
        Console.WriteLine($"SMOKE_SUITE {name} START");
        try
        {
            run();
            Console.WriteLine($"SMOKE_SUITE {name} PASS duration_ms={duration.ElapsedMilliseconds}");
        }
        catch
        {
            Console.Error.WriteLine($"SMOKE_SUITE {name} FAIL duration_ms={duration.ElapsedMilliseconds}");
            throw;
        }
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
