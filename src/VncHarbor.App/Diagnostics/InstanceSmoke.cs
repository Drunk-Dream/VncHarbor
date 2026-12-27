using System.Diagnostics;
using System.IO;

namespace VncHarbor.App;

internal static class InstanceSmoke
{
    public static int Child(string directory)
    {
        using var instance = SingleInstance.TryAcquire(directory);
        return instance != null ? 0 : SingleInstance.RequestActivation(directory) ? 11 : 12;
    }

    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "VncHarbor-instance-" + Guid.NewGuid().ToString("N"));
        try
        {
            int activated = 0;
            using (var primary = SingleInstance.TryAcquire(root) ?? throw new InvalidOperationException("Instance smoke: lock unavailable"))
            {
                primary.Listen(() => { Interlocked.Increment(ref activated); return true; });
                if (RunChild(root) != 11 || Volatile.Read(ref activated) != 1)
                    throw new InvalidOperationException("Instance smoke: secondary did not activate primary");
            }
            if (RunChild(root) != 0) throw new InvalidOperationException("Instance smoke: released lock could not be reacquired");
            Console.WriteLine("Instance smoke: duplicate activation and release passed.");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static int RunChild(string directory)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute=false };
        info.ArgumentList.Add("--smoke-instance");
        info.ArgumentList.Add(directory);
        using var child = Process.Start(info) ?? throw new InvalidOperationException("Instance smoke: child unavailable");
        if (!child.WaitForExit(15000))
        {
            child.Kill(entireProcessTree: true);
            child.WaitForExit(5000);
            throw new InvalidOperationException("Instance smoke: child timeout");
        }
        return child.ExitCode;
    }
}
