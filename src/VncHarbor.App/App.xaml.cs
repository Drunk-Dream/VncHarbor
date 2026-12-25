using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VncHarbor.Core;
using Microsoft.Win32;

namespace VncHarbor.App;

public partial class App : Application
{
    private ShellViewModel? viewModel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var smokeTest = Array.IndexOf(e.Args, "--smoke-test") >= 0;
        var screenshotIndex = Array.IndexOf(e.Args, "--screenshot");
        if (smokeTest && screenshotIndex >= 0 && screenshotIndex == e.Args.Length - 1)
        {
            Console.Error.WriteLine("--screenshot requires a file path.");
            Shutdown(2);
            return;
        }

        var screenshot = smokeTest && screenshotIndex >= 0 ? e.Args[screenshotIndex + 1] : null;
        var model = new ShellViewModel();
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
            window.ContentRendered += (_, _) => RunSmokeTest(window, model, screenshot);
        }

        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged;
        if (viewModel is not null)
            viewModel.PropertyChanged -= ModelChanged;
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

    private void RunSmokeTest(MainWindow window, ShellViewModel model, string? screenshot)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (!window.IsVisible || window.ActualWidth <= 0 || window.ActualHeight <= 0)
                    throw new InvalidOperationException("The WPF shell did not render.");
                if (!Path.IsPathFullyQualified(AppPaths.DataDirectory))
                    throw new InvalidOperationException("The application data path is not absolute.");

                model.Navigate.Execute(ShellViewModel.Favorites);
                model.ChangeView.Execute(ShellViewModel.ListMode);
                model.SelectTheme.Execute(ShellViewModel.DarkTheme);
                model.ToggleSettings.Execute(null);
                window.UpdateLayout();
                if (model.ActiveSection != ShellViewModel.Favorites ||
                    !model.IsListView || !model.IsSettingsVisible ||
                    !Equals(Resources["ThemeName"], ShellViewModel.DarkTheme))
                    throw new InvalidOperationException("Navigation, settings, view and theme smoke check failed.");

                model.Navigate.Execute(ShellViewModel.All);
                model.ChangeView.Execute(ShellViewModel.CardMode);
                model.SelectTheme.Execute(ShellViewModel.LightTheme);
                model.ToggleSettings.Execute(null);
                window.UpdateLayout();

                if (screenshot is not null)
                    SaveSyntheticPreview(window, screenshot);
                Console.WriteLine("VncHarbor WPF shell smoke check passed.");
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Trace.TraceError(ex.ToString());
                Shutdown(1);
            }
        }, DispatcherPriority.ContextIdle);
    }

    private static void SaveSyntheticPreview(MainWindow window, string path)
    {
        var content = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(content);
        var bitmap = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX)),
            Math.Max(1, (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY)),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var location = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(location)!);
        using var file = File.Create(location);
        encoder.Save(file);
    }
}
