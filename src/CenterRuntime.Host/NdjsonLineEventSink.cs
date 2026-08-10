using System.Text.Json;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace CenterRuntime.Host;

public sealed class NdjsonLineEventSink : ILineEventSink, IAsyncDisposable
{
    private readonly string _path;
    private readonly string _runId;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _sequence;

    public NdjsonLineEventSink(string path, string runId)
    {
        _path = Path.GetFullPath(path);
        _runId = runId;
    }

    public async Task RecordAsync(LineRuntimeEvent runtimeEvent, CancellationToken cancellationToken)
    {
        var record = new
        {
            simulationRunId = _runId,
            componentSequence = Interlocked.Increment(ref _sequence),
            sourceTime = runtimeEvent.OccurredAt,
            receivedTime = DateTimeOffset.UtcNow,
            component = "center-runtime",
            kind = runtimeEvent.Kind,
            correlationId = runtimeEvent.CorrelationId.Value,
            transitId = runtimeEvent.TransitId?.Value,
            modelVersion = "line-control-v1",
            profileVersion = "synthetic-conveyor-v1",
            payload = runtimeEvent.Payload,
        };
        var data = JsonSerializer.SerializeToUtf8Bytes(record);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await using var stream = new FileStream(
                _path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous);
            await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync("\n"u8.ToArray(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
