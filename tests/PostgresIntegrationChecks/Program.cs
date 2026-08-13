using CenterRuntime.Postgres;
using CustomsPostalLogistics.LineHandling.Runtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

var connectionString = Environment.GetEnvironmentVariable("CENTER_RUNTIME_POSTGRES");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("CENTER_RUNTIME_POSTGRES is required for real PostgreSQL integration checks.");
    return 2;
}

if (args is ["slice4-evidence", var scenarioPath, var outputPath, var evidenceLineId])
{
    return await Slice4ComposeEvidenceWriter.WriteAsync(
        connectionString,
        evidenceLineId,
        scenarioPath,
        outputPath,
        CancellationToken.None);
}

if (args is ["slice5-evidence", var caseIdText, var slice5OutputPath] && Guid.TryParse(caseIdText, out var evidenceCaseId))
{
    return await Slice5ComposeEvidenceWriter.WriteAsync(
        connectionString,
        evidenceCaseId,
        slice5OutputPath,
        CancellationToken.None);
}

var options = new DbContextOptionsBuilder<CenterRuntimeDbContext>()
    .UseNpgsql(connectionString)
    .Options;
await using (var context = new CenterRuntimeDbContext(options))
{
    var pending = await context.Database.GetPendingMigrationsAsync();
    Check(!pending.Any(), "database migrator must run before the application checks");
}

var factory = new PooledDbContextFactory<CenterRuntimeDbContext>(options);
var transitionStore = new TransitionStore(factory);
var inbox = new InboxStore(factory);
var lineId = $"integration-{Guid.NewGuid():N}";
var firstAcquisition = await LineLease.AcquireAsync(
    connectionString,
    lineId,
    "owner-first",
    TimeProvider.System,
    TimeSpan.FromMilliseconds(100),
    CancellationToken.None);
var firstLease = firstAcquisition switch
{
    LineLeaseAcquired(var lease) => lease,
    LineLeaseUnavailable => throw new InvalidOperationException("first owner must acquire advisory lease"),
};
var secondWhileHeld = await LineLease.AcquireAsync(
    connectionString,
    lineId,
    "owner-blocked",
    TimeProvider.System,
    TimeSpan.FromMilliseconds(100),
    CancellationToken.None);
Check(secondWhileHeld is LineLeaseUnavailable, "second owner must not acquire the active line");

var effectId = Guid.NewGuid();
var snapshot = LineAggregate.Starting(lineId, firstLease.Epoch) with { Mode = LineOperationalMode.Operational };
var effect = new PhysicalEffect(
    effectId,
    firstLease.Epoch,
    1,
    "canonical-payload-hash",
    "Dp2Hold",
    null,
    0,
    PhysicalEffectStatus.Pending);
var committed = await transitionStore.CommitAsync(new TransitionRequest(
    lineId,
    0,
    firstLease.Epoch,
    snapshot,
    [new DomainEvent("IntegrationStarted", "{}", DateTimeOffset.UtcNow)],
    [effect]), DateTimeOffset.UtcNow, CancellationToken.None);
Check(committed is TransitionCommitted(1), "snapshot, history, and effect must commit atomically");
var revisionConflict = await transitionStore.CommitAsync(new TransitionRequest(
    lineId,
    0,
    firstLease.Epoch,
    snapshot,
    [],
    []), DateTimeOffset.UtcNow, CancellationToken.None);
Check(revisionConflict is TransitionRevisionConflict, "stale aggregate revision must be explicit");

var claimed = await transitionStore.ClaimNextAsync(
    lineId,
    firstLease.Epoch,
    DateTimeOffset.UtcNow,
    CancellationToken.None);
Check(claimed is { EffectId: var claimedId, Status: PhysicalEffectStatus.Claimed } && claimedId == effectId,
    "active lease claims one pending effect");
Check(claimed is { RequiresReconciliation: false },
    "a newly claimed effect is dispatchable; only a claimed effect found during recovery reconciles");
Check(await transitionStore.AdvanceEffectAsync(
        effectId,
        firstLease.Epoch,
        PhysicalEffectStatus.Claimed,
        PhysicalEffectStatus.DispatchUncertain,
        DateTimeOffset.UtcNow,
        CancellationToken.None),
    "uncertain dispatch is durable and non-terminal");

var messageId = $"message-{Guid.NewGuid():N}";
var accepted = await inbox.PutAsync("matrix", "v1", messageId, "hash-1", "{}", DateTimeOffset.UtcNow, CancellationToken.None);
var replay = await inbox.PutAsync("matrix", "v1", messageId, "hash-1", "{}", DateTimeOffset.UtcNow, CancellationToken.None);
var conflict = await inbox.PutAsync("matrix", "v1", messageId, "hash-2", "{}", DateTimeOffset.UtcNow, CancellationToken.None);
Check(accepted is InboxAccepted && replay is InboxReplay && conflict is InboxConflict,
    "inbox key and payload hash distinguish accept, replay, and conflict");

var lostToken = firstLease.LeaseLost;
var firstEpoch = firstLease.Epoch;
await firstLease.DisposeAsync();
Check(lostToken.IsCancellationRequested, "lease connection loss cancels physical dispatch token immediately");
var secondAcquisition = await LineLease.AcquireAsync(
    connectionString,
    lineId,
    "owner-second",
    TimeProvider.System,
    TimeSpan.FromMilliseconds(100),
    CancellationToken.None);
await using var secondLease = secondAcquisition switch
{
    LineLeaseAcquired(var lease) => lease,
    LineLeaseUnavailable => throw new InvalidOperationException("successor acquires only after session lock release"),
};
Check(secondLease.Epoch > firstEpoch, "successor receives a newer fencing epoch");

var ownershipLost = await transitionStore.CommitAsync(new TransitionRequest(
    lineId,
    1,
    firstEpoch,
    snapshot with { AggregateRevision = 1 },
    [],
    []), DateTimeOffset.UtcNow, CancellationToken.None);
Check(ownershipLost is TransitionOwnershipLost, "stale owner cannot commit even with current revision");
var recovery = await transitionStore.LoadRecoverySetAsync(lineId, secondLease.Epoch, CancellationToken.None);
Check(recovery.Any(item => item.EffectId == effectId && item.RequiresReconciliation),
    "claimed/written effects from an older epoch require reconciliation");

await PostalPostgresChecks.RunAsync(connectionString, options, CancellationToken.None);

Console.WriteLine("PostgreSQL transition, inbox, lease, fencing, recovery, plan, postal mailbox, and upgrade checks passed.");
return 0;

static void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
