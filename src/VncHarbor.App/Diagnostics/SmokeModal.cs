using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace VncHarbor.App;

/// <summary>Runs an actual owned modal in a bounded nested dispatcher loop.</summary>
internal static class SmokeModal
{
    internal static void Run<T>(Window owner, Action open, Action<T> inspect, Action sync, string label)
        where T : Window
    {
        bool visited = false;
        Exception? failure = null;
        Console.WriteLine(label + ": opening " + typeof(T).Name + ".");
        // A periodic callback survives pre-modal layout pumps. A wrong or
        // unexpectedly delayed owned dialog cannot hang the smoke suite.
        var watch = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.ContextIdle, owner.Dispatcher)
            { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) =>
        {
            var visible = owner.OwnedWindows.Cast<Window>().Where(d => d.IsVisible).ToArray();
            var dialog = visible.OfType<T>().FirstOrDefault();
            if (watch.Elapsed.TotalSeconds >= 5)
                failure ??= new TimeoutException("Expected owned modal did not appear within five seconds.");
            // A pre-modal layout pump may run longer than the deadline. Keep
            // observing until open returns or its delayed window can be closed.
            if (visible.Length == 0) return;
            timer.Stop();
            try
            {
                if (failure is not null) return;
                if (dialog is null || visible.Length != 1)
                    throw new InvalidOperationException("Command did not open exactly its expected owned modal dialog.");
                visited = true;
                inspect(dialog);
            }
            catch (Exception ex) { failure ??= ex; }
            finally
            {
                foreach (var child in visible)
                    if (child.IsVisible) child.Close();
            }
        };
        timer.Start();
        try { open(); sync(); }
        finally { timer.Stop(); }
        if (failure is not null) throw new InvalidOperationException(label + ": modal smoke failed.", failure);
        if (!visited) throw new InvalidOperationException(label + ": expected modal window was not visited.");
        Console.WriteLine(label + ": completed " + typeof(T).Name + ".");
    }
}
