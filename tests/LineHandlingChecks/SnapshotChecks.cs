using CenterRuntime.Host;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace LineHandlingChecks;

internal static class SnapshotChecks
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"cpl-snapshot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "line-state-v1.json");
        try
        {
            var store = new FileLineSnapshotStore(path);
            var missing = await store.LoadAsync(CancellationToken.None);
            Check.True(missing is LineSnapshotMissing, "an absent snapshot must be explicit");

            var expected = new LineSnapshot(
                "1",
                "ready",
                null,
                null,
                17,
                2,
                1,
                false,
                false,
                false,
                null);
            await store.SaveAsync(expected, CancellationToken.None);
            var actual = await store.LoadAsync(CancellationToken.None);
            Check.True(
                actual is LineSnapshotLoaded(var loaded) && loaded == expected,
                "line snapshot must round-trip through the real JSON store");

            File.WriteAllText(path, "{not-json", System.Text.Encoding.UTF8);
            var corrupt = await store.LoadAsync(CancellationToken.None);
            Check.True(
                corrupt is LineSnapshotRejected("snapshot-json-invalid"),
                "corrupt line snapshot must be a rejected load outcome");

            File.WriteAllText(path, "null", System.Text.Encoding.UTF8);
            var jsonNull = await store.LoadAsync(CancellationToken.None);
            Check.True(
                jsonNull is LineSnapshotRejected("snapshot-json-null"),
                "JSON null must be a rejected load outcome");

            var unsupported = LineControl.Restore(expected with { SchemaVersion = "2" });
            Check.True(
                unsupported is LineRestoreRejected("unsupported-snapshot-schema"),
                "unsupported snapshot schema must be an explicit restore rejection");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
