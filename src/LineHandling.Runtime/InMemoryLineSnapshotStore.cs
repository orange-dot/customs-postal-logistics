namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed class InMemoryLineSnapshotStore(LineSnapshot? initialSnapshot = null) : ILineSnapshotStore
{
    private LineSnapshot? _snapshot = initialSnapshot;

    public Task<LoadLineSnapshotOutcome> LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LoadLineSnapshotOutcome outcome = _snapshot is null
            ? new LineSnapshotMissing()
            : new LineSnapshotLoaded(_snapshot);
        return Task.FromResult(outcome);
    }

    public Task SaveAsync(LineSnapshot snapshot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _snapshot = snapshot;
        return Task.CompletedTask;
    }
}
