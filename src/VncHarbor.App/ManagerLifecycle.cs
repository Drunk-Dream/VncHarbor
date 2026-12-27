using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using VncHarbor.Core;
using VncHarbor.App.Localization;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace VncHarbor.App;

/// <summary>Owns the manager's window and tray lifecycle, never the Viewer processes.</summary>
internal sealed class ManagerLifecycle : IDisposable
{
    private readonly Window window;
    private readonly ApplicationPreferenceState preferences;
    private readonly Action<MainMessage> notice;
    private Forms.NotifyIcon? tray;
    private Forms.ContextMenuStrip? menu;
    private Drawing.Icon? icon;
    private bool exiting, disposed;

    public bool MinimizeToTray => preferences.Current.MinimizeToTray;
    internal Forms.ContextMenuStrip? TrayMenu => menu;
    internal bool TrayVisible => tray?.Visible == true;
    internal Drawing.Icon? TrayIcon => tray?.Icon;

    public ManagerLifecycle(Window window, ApplicationPreferenceState preferences, Action<MainMessage> notice)
    {
        this.window = window;
        this.preferences = preferences;
        this.notice = notice;
        window.Closing += Closing;
        window.Closed += Closed;
        Loc.LanguageChanged += LanguageChanged;
    }

    private void EnsureTray()
    {
        if (tray != null) return;
        try
        {
            icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ??
                (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
            menu = new Forms.ContextMenuStrip();
            menu.Items.Add(Loc.Get("Main_TrayOpen"), null, (_, _) => Restore());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(Loc.Get("Main_TrayExit"), null, (_, _) => Exit());
            tray = new Forms.NotifyIcon { Icon = icon, Text = "VncHarbor", ContextMenuStrip = menu };
            tray.MouseDoubleClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) Restore();
            };
        }
        catch
        {
            ReleaseTray();
            throw;
        }
    }

    private void Closing(object? sender, CancelEventArgs e)
    {
        if (exiting || !MinimizeToTray)
        {
            exiting = true;
            return;
        }
        e.Cancel = true;
        try
        {
            EnsureTray();
            tray!.Visible = true;
            window.Hide();
        }
        catch (Exception)
        {
            ReleaseTray();
            if (!window.IsVisible) window.Show();
            notice(new MainMessage("Main_TrayFailed"));
        }
    }

    public bool Restore()
    {
        if (disposed || exiting || window.Dispatcher.HasShutdownStarted) return false;
        // Restore first; keep the tray available if the window cannot be shown.
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (tray != null) tray.Visible = false;
        var target = window.OwnedWindows.OfType<Window>().LastOrDefault(w => w.IsVisible) ?? window;
        target.Activate();
        // Windows may deny foreground activation. A visible restored manager
        // is nevertheless a successful activation request.
        return window.IsVisible && window.WindowState != WindowState.Minimized;
    }

    public void Exit()
    {
        if (disposed || exiting) return;
        exiting = true;
        // Don't dispose the native menu directly inside its Click message.
        window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => window.Close()));
    }

    public void AllowSessionEnding() => exiting = true;

    private void LanguageChanged(object? sender, EventArgs e)
    {
        if (menu is null) return;
        menu.Items[0].Text = Loc.Get("Main_TrayOpen");
        menu.Items[2].Text = Loc.Get("Main_TrayExit");
    }

    private void Closed(object? sender, EventArgs e) => Dispose();

    private void ReleaseTray()
    {
        if (tray != null)
        {
            tray.Visible = false;
            tray.Dispose();
            tray = null;
        }
        menu?.Dispose();
        menu = null;
        icon?.Dispose();
        icon = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        window.Closing -= Closing;
        window.Closed -= Closed;
        Loc.LanguageChanged -= LanguageChanged;
        ReleaseTray();
    }
}
