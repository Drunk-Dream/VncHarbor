using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Win32;
using VncHarbor.App.Localization;
using VncHarbor.Core;

namespace VncHarbor.App;

public partial class MainWindow
{
    private void RefreshExchangeMenu(object sender, RoutedEventArgs e)
    {
        ImportConnectionsItem.IsEnabled = Model?.CanExchange == true;
        ExportAllItem.IsEnabled = Model is { CanExchange: true } model && model.ExportableConnections.Count != 0;
        SelectConnectionsItem.IsEnabled = Model is { HasItems: true, IsBatchMode: false };
    }

    private void SelectConnections(object sender, RoutedEventArgs e)
    {
        if (Model is not { HasItems: true } model) return;
        model.BeginBatch();
        BatchSelectAllButton.Focus();
    }

    private void SelectAllBatch(object sender, RoutedEventArgs e) => Model?.SelectAllBatch();
    private void ClearBatch(object sender, RoutedEventArgs e) => Model?.ClearBatch();
    private void ExitBatch(object sender, RoutedEventArgs e)
    {
        Model?.ExitBatch();
        MoreButton.Focus();
    }

    private void ExportAll(object sender, RoutedEventArgs e)
    {
        if (Model is { CanExchange: true } model)
            ExportConnections(model.ExportableConnections.Select(profile => profile.Id).ToArray());
    }

    private void ExportConnections(Guid[] ids, bool requireBatchTarget = false)
    {
        if (Model is not { CanExchange: true } model || ids.Length == 0) return;
        using var options = new ExchangePasswordDialog(exporting: true) { Owner = this };
        if (options.ShowDialog() != true) return;
        using var passphrase = options.TakePassphrase();
        var destination = PickExchangeFile(exporting: true);
        if (destination is null) return;
        byte[]? file = null;
        try
        {
            if (!IsExchangeDestinationAllowed(destination, DataDirectory ?? AppPaths.DataDirectory, AppContext.BaseDirectory))
            {
                model.ShowNotice(new MainMessage("Main_ExportProtectedLocation"));
                return;
            }
            if (requireBatchTarget && (!ReferenceEquals(Model, model) || !model.IsCurrentBatchTarget(ids)))
            {
                model.ShowNotice(new MainMessage("Main_BatchChanged"));
                return;
            }
            file = model.ExportConnections(ids, passphrase);
            WriteExchangeFile(destination, file);
            model.ShowNotice(new MainMessage("Main_ExportComplete", ids.Length));
        }
        catch (ConnectionExchangeCredentialUnavailableException) { model.ShowNotice(new MainMessage("Main_ExportPasswordUnavailable")); }
        catch (InvalidDataException) { model.ShowNotice(new MainMessage("Main_ExportInvalid")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException or InvalidOperationException)
        { model.ShowNotice(new MainMessage("Main_ExportFailed")); }
        finally { if (file is not null) CryptographicOperations.ZeroMemory(file); }
    }

    private void ImportConnections(object sender, RoutedEventArgs e)
    {
        if (Model is not { CanExchange: true } model) return;
        var source = PickExchangeFile(exporting: false);
        if (source is null) return;
        byte[]? file = null;
        try
        {
            file = ReadExchangeFile(source);
            if (ConnectionExchange.IsEncrypted(file))
            {
                using var prompt = new ExchangePasswordDialog(exporting: false) { Owner = this };
                if (prompt.ShowDialog() != true) return;
                using var passphrase = prompt.TakePassphrase();
                using var document = ConnectionExchange.Read(file, passphrase);
                ImportDocument(model, document);
            }
            else
            {
                using var document = ConnectionExchange.Read(file);
                ImportDocument(model, document);
            }
        }
        catch (CryptographicException) { model.ShowNotice(new MainMessage("Main_ImportAuthenticationFailed")); }
        catch (InvalidDataException) { model.ShowNotice(new MainMessage("Main_ImportInvalidFile")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { model.ShowNotice(new MainMessage("Main_ImportReadFailed")); }
        finally { if (file is not null) CryptographicOperations.ZeroMemory(file); }
    }

    private void ImportDocument(ShellViewModel model, ExchangeDocument document)
    {
        var plan = model.PlanImport(document);
        IReadOnlyDictionary<int, string?> resolutions = new Dictionary<int, string?>();
        if (plan.Conflicts.Count != 0)
        {
            var conflicts = new ImportConflictsDialog(plan) { Owner = this };
            if (conflicts.ShowDialog() != true) return;
            resolutions = conflicts.Resolutions;
        }

        if (model.CommitImport(plan, resolutions, out var count) is { } error)
        {
            model.ShowNotice(error);
            return;
        }
        // The repository's cleanup warning, if present, must remain visible.
        var done = new MainMessage(count == 0 ? "Main_ImportNone" : "Main_ImportComplete", count);
        if (model.HasNotice) model.AppendNotice(done); else model.ShowNotice(done);
    }

    // The isolated smoke tests supply a synthetic file path without automating
    // the Windows file picker; the real forms, codec and repository remain in use.
    internal Func<bool, string?>? ExchangeFilePickerOverride { get; set; }

    private string? PickExchangeFile(bool exporting)
    {
        if (ExchangeFilePickerOverride is { } pick) return pick(exporting);
        if (exporting)
        {
            var dialog = new SaveFileDialog
            {
                Title = Loc.Get("Main_ExportFile"), Filter = Loc.Get("Main_ExchangeFilter"),
                DefaultExt = ".json", AddExtension = true, FileName = "VncHarbor-connections.json",
                OverwritePrompt = true, CheckPathExists = true,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }
        var source = new OpenFileDialog
        {
            Title = Loc.Get("Main_ImportFile"), Filter = Loc.Get("Main_ExchangeFilter"),
            DefaultExt = ".json", CheckFileExists = true, Multiselect = false
        };
        return source.ShowDialog(this) == true ? source.FileName : null;
    }

    // The exchange schema is deliberately incompatible with the live catalogue.
    // Protect the live data root and runtime metadata in the install root,
    // including directory junctions and supported symbolic links. Ordinary
    // user-chosen backups alongside a portable installation remain valid.
    internal static bool IsExchangeDestinationAllowed(string path, string dataRoot, string installRoot)
    {
        try
        {
            if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase)) return false;
            var destination = ResolveExistingLinks(path);
            if (!string.Equals(Path.GetExtension(destination), ".json", StringComparison.OrdinalIgnoreCase) ||
                Within(destination, ResolveExistingLinks(dataRoot))) return false;
            var basename = Path.GetFileName(destination);
            bool runtimeMetadata = basename.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
                basename.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) ||
                basename.EndsWith(".runtimeconfig.dev.json", StringComparison.OrdinalIgnoreCase);
            return !runtimeMetadata || !Within(destination, ResolveExistingLinks(installRoot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }

        static bool Within(string candidate, string root)
        {
            string relative = Path.GetRelativePath(root, candidate);
            return relative == "." || !Path.IsPathRooted(relative) &&
                relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
    }

    private static string ResolveExistingLinks(string path)
    {
        string full = Path.GetFullPath(path);
        string current = Path.GetPathRoot(full)!;
        foreach (string segment in full[current.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            string next = Path.Combine(current, segment);
            FileSystemInfo entry = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            current = entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint)
                ? (entry.ResolveLinkTarget(returnFinalTarget: true) ?? throw new IOException("Unresolved exchange destination.")).FullName
                : next;
        }
        return Path.GetFullPath(current);
    }

    // Read through a bounded stream, rejecting invalid size before allocating.
    internal static byte[] ReadExchangeFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > ConnectionExchange.MaximumFileBytes)
            throw new InvalidDataException("Invalid exchange file length.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Exchange file changed.");
        return bytes;
    }

    // A failed write never truncates an existing export. The temporary file is
    // in the destination directory and contains only the same serialized payload.
    internal static void WriteExchangeFile(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temp = Path.Combine(directory, ".vncharbor-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
