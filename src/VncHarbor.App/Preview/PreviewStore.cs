using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using VncHarbor.Core;

namespace VncHarbor.App;

internal sealed record PreviewSnapshot(byte[] Png, DateTimeOffset CapturedAt);

// A single atomic envelope contains the image and its actual capture time.
// No desktop data or timestamps need to be written into the connection catalogue.
internal sealed class PreviewStore(string appDataDirectory, LocalDiagnostics? diagnostics = null) : IPreviewCleanup
{
    private readonly string directory = Path.Combine(appDataDirectory, "previews");
    private readonly Dictionary<Guid,long> revisions = [];
    private readonly PreviewDiagnosticRate readRate = new();
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private const int Magic = 0x32504856; // VHP2: endpoint/account bound
    private const int MaxBytes = 2 * 1024 * 1024;
    public event Action<Guid,PreviewSnapshot?>? Changed;

    private string FilePath(Guid id) => Path.Combine(directory, id.ToString("N") + ".preview");
    public long Revision(Guid id) => revisions.GetValueOrDefault(id);
    // Bound decoded memory before handing an untrusted or damaged local file
    // to the image decoder. The decoder still checks the actual PNG structure.
    internal static bool HasBoundedPngHeader(ReadOnlySpan<byte> png)
    {
        if (png.Length is < 33 or > MaxBytes ||
            !png[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadUInt32BigEndian(png[8..12]) != 13 ||
            !png[12..16].SequenceEqual("IHDR"u8)) return false;
        return BinaryPrimitives.ReadUInt32BigEndian(png[16..20]) is > 0 and <= 640 &&
            BinaryPrimitives.ReadUInt32BigEndian(png[20..24]) is > 0 and <= 400;
    }

    private static bool Valid(byte[] png)
    {
        if (!HasBoundedPngHeader(png)) return false;
        try
        {
            using var stream = new MemoryStream(png, false);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames.Count == 1 && decoder.Frames[0].PixelWidth is > 0 and <= 640 &&
                decoder.Frames[0].PixelHeight is > 0 and <= 400;
        }
        catch (Exception) { return false; }
    }

    internal void ReportRead(PreviewObservation observation)
    {
        if (diagnostics != null && readRate.ShouldWrite(observation, elapsed.Elapsed))
            diagnostics.Write(DiagnosticLevel.Warning, DiagnosticEvent.PreviewRead, observation: observation);
    }

    public PreviewSnapshot? Load(ConnectionProfile profile)
    {
        PreviewSnapshot? Invalid()
        {
            ReportRead(new(PreviewStatus.StoredPreviewInvalid, PreviewStage.Read));
            return null;
        }
        try
        {
            using var stream = File.OpenRead(FilePath(profile.Id));
            using var reader = new BinaryReader(stream);
            if (reader.ReadInt32() != Magic) return Invalid();
            // An account mismatch is expected when restoring a catalogue;
            // never expose the digest or display the prior account's image.
            var digest = reader.ReadBytes(32);
            if (digest.Length != 32) return Invalid();
            if (!digest.SequenceEqual(Convert.FromHexString(ConnectionAccount.Digest(profile)))) return null;
            var timestamp = new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero);
            var length = reader.ReadInt32();
            if (length is <= 0 or > MaxBytes || stream.Length - stream.Position != length) return Invalid();
            var bytes = reader.ReadBytes(length);
            return Valid(bytes) ? new(bytes, timestamp) : Invalid();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception ex)
        {
            ReportRead(new(PreviewStatus.StoredPreviewReadFailed, PreviewStage.Read, ex.HResult));
            return null;
        }
    }

    public PreviewStatus Save(ConnectionProfile profile, PreviewSnapshot snapshot, long? expectedRevision = null)
    {
        var id = profile.Id;
        if (expectedRevision is long revision && Revision(id) != revision) return PreviewStatus.RevisionChanged;
        if (!Valid(snapshot.Png)) return PreviewStatus.InvalidPng;
        Directory.CreateDirectory(directory);
        var file = FilePath(id);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new BinaryWriter(stream);
                writer.Write(Magic);
                writer.Write(Convert.FromHexString(ConnectionAccount.Digest(profile)));
                writer.Write(snapshot.CapturedAt.UtcTicks);
                writer.Write(snapshot.Png.Length);
                writer.Write(snapshot.Png);
                writer.Flush();
                stream.Flush(true);
            }
            File.Move(temp, file, overwrite: true);
        }
        finally { File.Delete(temp); }
        Changed?.Invoke(id, snapshot);
        return PreviewStatus.Saved;
    }

    public void Delete(Guid id)
    {
        try
        {
            revisions[id] = Revision(id) + 1;
            if (Directory.Exists(directory)) File.Delete(FilePath(id));
            Changed?.Invoke(id, null);
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.PreviewDelete, DiagnosticStatus.Succeeded);
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.PreviewDelete, DiagnosticStatus.Failed, ex);
            throw;
        }
    }

    public Task DeletePreviewAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Delete(id);
        return Task.CompletedTask;
    }
}
