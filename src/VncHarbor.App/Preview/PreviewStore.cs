using System.IO;
using System.Windows.Media.Imaging;
using VncHarbor.Core;

namespace VncHarbor.App;

internal sealed record PreviewSnapshot(byte[] Png, DateTimeOffset CapturedAt);

// A single atomic envelope contains the image and its actual capture time.
// No desktop data or timestamps need to be written into the connection catalogue.
internal sealed class PreviewStore(string appDataDirectory) : IPreviewCleanup
{
    private readonly string directory = Path.Combine(appDataDirectory, "previews");
    private readonly Dictionary<Guid,long> revisions = [];
    private const int Magic = 0x31504856; // VHP1
    private const int MaxBytes = 2 * 1024 * 1024;
    public event Action<Guid,PreviewSnapshot?>? Changed;

    private string FilePath(Guid id) => Path.Combine(directory, id.ToString("N") + ".preview");
    public long Revision(Guid id) => revisions.GetValueOrDefault(id);
    private static bool Valid(byte[] png)
    {
        if (png.Length is < 8 or > MaxBytes) return false;
        try
        {
            using var stream = new MemoryStream(png, false);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames.Count == 1 && decoder.Frames[0].PixelWidth is > 0 and <= 640 &&
                decoder.Frames[0].PixelHeight is > 0 and <= 400;
        }
        catch (Exception) { return false; }
    }

    public PreviewSnapshot? Load(Guid id)
    {
        try
        {
            using var stream = File.OpenRead(FilePath(id));
            using var reader = new BinaryReader(stream);
            if (reader.ReadInt32() != Magic) return null;
            var timestamp = new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero);
            var length = reader.ReadInt32();
            if (length is <= 0 or > MaxBytes || stream.Length - stream.Position != length) return null;
            var bytes = reader.ReadBytes(length);
            return Valid(bytes) ? new(bytes, timestamp) : null;
        }
        catch (Exception) { return null; }
    }

    public bool Save(Guid id, PreviewSnapshot snapshot, long? expectedRevision = null)
    {
        if (expectedRevision is long revision && Revision(id) != revision) return false;
        if (!Valid(snapshot.Png)) return false;
        Directory.CreateDirectory(directory);
        var file = FilePath(id);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new BinaryWriter(stream);
                writer.Write(Magic);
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
        return true;
    }

    public void Delete(Guid id)
    {
        revisions[id] = Revision(id) + 1;
        if (Directory.Exists(directory)) File.Delete(FilePath(id));
        Changed?.Invoke(id, null);
    }

    public Task DeletePreviewAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Delete(id);
        return Task.CompletedTask;
    }
}
