using CustomsPostalLogistics.LineHandling.Runtime;

namespace Slice1Acceptance;

internal sealed class TimelineLineEventSink(ComponentTimelineWriter writer) : ILineEventSink
{
    public Task RecordAsync(LineRuntimeEvent runtimeEvent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        writer.Record(
            runtimeEvent.Kind,
            runtimeEvent.CorrelationId.Value,
            runtimeEvent.TransitId?.Value,
            runtimeEvent.Payload.ToDictionary(
                item => item.Key,
                item => (object?)item.Value,
                StringComparer.Ordinal));
        return Task.CompletedTask;
    }
}
