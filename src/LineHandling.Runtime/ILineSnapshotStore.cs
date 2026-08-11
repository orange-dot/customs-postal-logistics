namespace CustomsPostalLogistics.LineHandling.Runtime;

public interface ILineSnapshotStore
{
    Task<LoadLineSnapshotOutcome> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(LineSnapshot snapshot, CancellationToken cancellationToken);
}
