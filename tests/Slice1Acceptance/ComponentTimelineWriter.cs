using System.Text.Json;

namespace Slice1Acceptance;

internal sealed class ComponentTimelineWriter
{
    private readonly string _runId;
    private readonly string _component;
    private readonly string _modelVersion;
    private readonly string _path;
    private readonly Func<DateTimeOffset> _clock;
    private long _sequence;

    public ComponentTimelineWriter(
        string runId,
        string component,
        string modelVersion,
        string path,
        Func<DateTimeOffset> clock)
    {
        _runId = runId;
        _component = component;
        _modelVersion = modelVersion;
        _path = Path.GetFullPath(path);
        _clock = clock;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
    }

    public void Record(
        string kind,
        string correlationId,
        string? transitId = null,
        IReadOnlyDictionary<string, object?>? payload = null)
    {
        var now = _clock();
        var record = new
        {
            simulationRunId = _runId,
            componentSequence = Interlocked.Increment(ref _sequence),
            sourceTime = now,
            receivedTime = now,
            component = _component,
            kind,
            correlationId,
            transitId,
            modelVersion = _modelVersion,
            profileVersion = "synthetic-conveyor-v1",
            payload = payload ?? new Dictionary<string, object?>(),
        };
        File.AppendAllText(_path, JsonSerializer.Serialize(record) + "\n");
    }
}
