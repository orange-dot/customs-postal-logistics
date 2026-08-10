namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed class InMemoryLineSnapshotStore : ILineSnapshotStore
{
    private LineSnapshot? _snapshot;

    public Task<LineSnapshot?> LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_snapshot);
    }

    public Task SaveAsync(LineSnapshot snapshot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _snapshot = snapshot;
        return Task.CompletedTask;
    }
}
