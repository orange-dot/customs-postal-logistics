using System.Text.Json;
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
            Check.True(actual == expected, "line snapshot must round-trip through the real JSON store");

            File.WriteAllText(path, "{not-json", System.Text.Encoding.UTF8);
            try
            {
                await store.LoadAsync(CancellationToken.None);
                throw new InvalidOperationException("corrupt line snapshot was accepted");
            }
            catch (JsonException)
            {
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
