namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed class InMemoryLineEventSink : ILineEventSink
{
    private readonly object _gate = new();
    private readonly List<LineRuntimeEvent> _events = [];

    public IReadOnlyList<LineRuntimeEvent> Events
    {
        get
        {
            lock (_gate)
            {
                return _events.ToArray();
            }
        }
    }

    public Task RecordAsync(LineRuntimeEvent runtimeEvent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _events.Add(runtimeEvent);
        }

        return Task.CompletedTask;
    }
}
