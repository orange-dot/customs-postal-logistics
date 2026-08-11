using System.Text.Json;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace CenterRuntime.Host;

public sealed class FileLineSnapshotStore(string path) : ILineSnapshotStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public async Task<LoadLineSnapshotOutcome> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return new LineSnapshotMissing();
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var snapshot = await JsonSerializer.DeserializeAsync<LineSnapshot>(
                stream,
                JsonOptions,
                cancellationToken).ConfigureAwait(false);
            return snapshot is null
                ? new LineSnapshotRejected("snapshot-json-null")
                : new LineSnapshotLoaded(snapshot);
        }
        catch (JsonException)
        {
            return new LineSnapshotRejected("snapshot-json-invalid");
        }
    }

    public async Task SaveAsync(LineSnapshot snapshot, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("Snapshot directory is unavailable.");
        Directory.CreateDirectory(directory);
        var temporary = fullPath + ".tmp";
        await using (var stream = new FileStream(
            temporary,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            4096,
            FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await JsonSerializer.SerializeAsync(
                stream,
                snapshot,
                JsonOptions,
                cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        File.Move(temporary, fullPath, overwrite: true);
    }
}
