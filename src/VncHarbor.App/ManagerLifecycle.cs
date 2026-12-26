using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using VncHarbor.Core;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace VncHarbor.App;

/// <summary>Owns the manager's window and tray lifecycle, never the Viewer processes.</summary>
internal sealed class ManagerLifecycle : IDisposable
{
    private readonly Window window;
    private readonly ApplicationSettings settings;
    private readonly Action<string> notice;
    private Forms.NotifyIcon? tray;
    private Forms.ContextMenuStrip? menu;
    private Drawing.Icon? icon;
    private bool exiting, disposed;

    public bool MinimizeToTray { get; private set; }
    internal Forms.ContextMenuStrip? TrayMenu => menu;
    internal bool TrayVisible => tray?.Visible == true;

    public ManagerLifecycle(Window window, ApplicationSettings settings, Action<string> notice)
    {
        this.window = window;
        this.settings = settings;
        this.notice = notice;
        try { MinimizeToTray = settings.ReadMinimizeToTray(); }
        catch (Exception)
        {
            notice("Application settings could not be read. Closing will exit the manager until you save a preference.");
        }
        window.Closing += Closing;
        window.Closed += Closed;
    }

    public void SaveCloseBehavior(bool value)
    {
        // Live behavior changes only after a successful atomic save.
        settings.SaveMinimizeToTray(value);
        MinimizeToTray = value;
    }

    private void EnsureTray()
    {
        if (tray != null) return;
        try
        {
            icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ??
                (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
            menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open VncHarbor", null, (_, _) => Restore());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) => Exit());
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
            notice("Could not minimize to the system tray. The manager is still open. Try again or change Settings → Application.");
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
        ReleaseTray();
    }
}
