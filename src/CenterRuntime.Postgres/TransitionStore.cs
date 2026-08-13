using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Postgres;

public sealed record TransitionRequest(
    string LineId,
    long ExpectedAggregateRevision,
    long ExpectedLineOwnerEpoch,
    LineAggregate Snapshot,
    IReadOnlyList<DomainEvent> Events,
    IReadOnlyList<PhysicalEffect> PendingEffects);

public sealed record RecoverableEffect(
    Guid EffectId,
    string LineId,
    long OwnerEpoch,
    long CommandSequence,
    string PayloadHash,
    string CommandKind,
    TransitId? TransitId,
    long ExpectedSnapshotRevision,
    PhysicalEffectStatus Status,
    bool RequiresReconciliation);

public sealed class TransitionStore(IDbContextFactory<CenterRuntimeDbContext> contextFactory)
{
    public async Task<LineAggregate?> LoadAsync(string lineId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.LineAggregates.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.LineId == lineId, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : LineAggregateMapper.FromJson(row.SnapshotJson);
    }

    public async Task<TransitionCommitOutcome> CommitAsync(
        TransitionRequest request,
        DateTimeOffset committedAt,
        CancellationToken cancellationToken)
    {
        Validate(request);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var owner = await context.LineOwners.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.LineId == request.LineId, cancellationToken)
            .ConfigureAwait(false);
        if (owner is null || owner.OwnerEpoch != request.ExpectedLineOwnerEpoch)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new TransitionOwnershipLost();
        }

        var aggregate = await context.LineAggregates
            .SingleOrDefaultAsync(candidate => candidate.LineId == request.LineId, cancellationToken)
            .ConfigureAwait(false);
        if (aggregate is null)
        {
            if (request.ExpectedAggregateRevision != 0)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new TransitionRevisionConflict();
            }

            aggregate = new LineAggregateEntity { LineId = request.LineId };
            context.LineAggregates.Add(aggregate);
        }
        else if (aggregate.AggregateRevision != request.ExpectedAggregateRevision)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new TransitionRevisionConflict();
        }

        var newRevision = checked(request.ExpectedAggregateRevision + 1);
        var persistedSnapshot = request.Snapshot with
        {
            AggregateRevision = newRevision,
            LineOwnerEpoch = request.ExpectedLineOwnerEpoch,
        };
        aggregate.AggregateRevision = newRevision;
        aggregate.LineOwnerEpoch = request.ExpectedLineOwnerEpoch;
        aggregate.SnapshotJson = LineAggregateMapper.ToJson(persistedSnapshot);
        aggregate.UpdatedAt = committedAt;

        foreach (var domainEvent in request.Events)
        {
            context.RuntimeEvents.Add(new RuntimeEventEntity
            {
                LineId = request.LineId,
                AggregateRevision = newRevision,
                Kind = domainEvent.Kind,
                Payload = System.Text.Json.JsonSerializer.Serialize(new { value = domainEvent.Payload }),
                OccurredAt = domainEvent.OccurredAt,
            });
        }

        foreach (var effect in request.PendingEffects)
        {
            context.PendingEffects.Add(new PendingEffectEntity
            {
                EffectId = effect.EffectId,
                LineId = request.LineId,
                OwnerEpoch = effect.OwnerEpoch,
                CommandSequence = effect.CommandSequence,
                PayloadHash = effect.PayloadHash,
                CommandKind = effect.CommandKind,
                TransitId = effect.TransitId?.Value,
                ExpectedSnapshotRevision = effect.ExpectedSnapshotRevision,
                Status = nameof(PhysicalEffectStatus.Pending),
                IsPhysical = true,
                UpdatedAt = committedAt,
            });
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new TransitionCommitted(newRevision);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new TransitionRevisionConflict();
        }
    }

    public async Task<RecoverableEffect?> ClaimNextAsync(
        string lineId,
        long activeOwnerEpoch,
        DateTimeOffset claimedAt,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var ownerMatches = await context.LineOwners.AsNoTracking()
            .AnyAsync(owner => owner.LineId == lineId && owner.OwnerEpoch == activeOwnerEpoch, cancellationToken)
            .ConfigureAwait(false);
        if (!ownerMatches)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var pendingStatus = nameof(PhysicalEffectStatus.Pending);
        var pending = await context.PendingEffects
            .FromSql($"""
                SELECT * FROM pending_effects
                WHERE line_id = {lineId} AND owner_epoch = {activeOwnerEpoch} AND status = {pendingStatus}
                ORDER BY command_sequence
                FOR UPDATE SKIP LOCKED
                LIMIT 1
                """)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (pending is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (pending.OwnerEpoch != activeOwnerEpoch)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return ToRecoverable(pending, requiresReconciliation: true);
        }

        pending.Status = nameof(PhysicalEffectStatus.Claimed);
        pending.ClaimedAt = claimedAt;
        pending.UpdatedAt = claimedAt;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecoverable(pending, requiresReconciliation: false);
    }

    public async Task<bool> AdvanceEffectAsync(
        Guid effectId,
        long activeOwnerEpoch,
        PhysicalEffectStatus expected,
        PhysicalEffectStatus next,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (!IsAllowedProgression(expected, next))
        {
            throw new ArgumentException($"Invalid effect progression {expected} -> {next}.", nameof(next));
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var effect = await context.PendingEffects.SingleOrDefaultAsync(row => row.EffectId == effectId, cancellationToken)
            .ConfigureAwait(false);
        if (effect is null || effect.OwnerEpoch != activeOwnerEpoch || effect.Status != expected.ToString())
        {
            return false;
        }

        var ownerMatches = await context.LineOwners.AsNoTracking()
            .AnyAsync(owner => owner.LineId == effect.LineId && owner.OwnerEpoch == activeOwnerEpoch, cancellationToken)
            .ConfigureAwait(false);
        if (!ownerMatches)
        {
            return false;
        }

        effect.Status = next.ToString();
        effect.UpdatedAt = at;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<RecoverableEffect>> LoadRecoverySetAsync(
        string lineId,
        long activeOwnerEpoch,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var terminal = nameof(PhysicalEffectStatus.Confirmed);
        var rows = await context.PendingEffects.AsNoTracking()
            .Where(effect => effect.LineId == lineId && effect.IsPhysical && effect.Status != terminal)
            .OrderBy(effect => effect.CommandSequence)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var claimed = nameof(PhysicalEffectStatus.Claimed);
        return rows.Select(row => ToRecoverable(
            row,
            row.OwnerEpoch != activeOwnerEpoch || row.Status == claimed)).ToArray();
    }

    public async Task<IReadOnlyList<PersistedRuntimeEvent>> LoadRuntimeEventsAsync(
        string lineId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.RuntimeEvents.AsNoTracking()
            .Where(item => item.LineId == lineId)
            .OrderBy(item => item.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(item => new PersistedRuntimeEvent(
            item.Id,
            item.LineId,
            item.AggregateRevision,
            item.Kind,
            item.Payload,
            item.OccurredAt)).ToArray();
    }

    private static RecoverableEffect ToRecoverable(PendingEffectEntity effect, bool requiresReconciliation) => new(
        effect.EffectId,
        effect.LineId,
        effect.OwnerEpoch,
        effect.CommandSequence,
        effect.PayloadHash,
        effect.CommandKind,
        effect.TransitId is null ? null : new TransitId(effect.TransitId),
        effect.ExpectedSnapshotRevision,
        Enum.Parse<PhysicalEffectStatus>(effect.Status),
        requiresReconciliation);

    private static bool IsAllowedProgression(PhysicalEffectStatus expected, PhysicalEffectStatus next) =>
        (expected, next) switch
        {
            (PhysicalEffectStatus.Claimed, PhysicalEffectStatus.Written) => true,
            (PhysicalEffectStatus.Claimed, PhysicalEffectStatus.DispatchUncertain) => true,
            (PhysicalEffectStatus.Written, PhysicalEffectStatus.DispatchUncertain) => true,
            (PhysicalEffectStatus.Written, PhysicalEffectStatus.DeviceAcknowledged) => true,
            (PhysicalEffectStatus.DispatchUncertain, PhysicalEffectStatus.DeviceAcknowledged) => true,
            (PhysicalEffectStatus.DeviceAcknowledged, PhysicalEffectStatus.PhysicallyObserved) => true,
            (PhysicalEffectStatus.PhysicallyObserved, PhysicalEffectStatus.Confirmed) => true,
            _ => false,
        };

    private static void Validate(TransitionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.LineId) || request.Snapshot.LineId != request.LineId)
        {
            throw new ArgumentException("Transition line identity is invalid.", nameof(request));
        }
        if (request.ExpectedAggregateRevision < 0 || request.ExpectedLineOwnerEpoch <= 0)
        {
            throw new ArgumentException("Transition expectations are invalid.", nameof(request));
        }
        if (request.PendingEffects.Any(effect =>
                effect.OwnerEpoch != request.ExpectedLineOwnerEpoch ||
                effect.Status != PhysicalEffectStatus.Pending))
        {
            throw new ArgumentException("Pending effects must belong to the expected owner epoch.", nameof(request));
        }
    }
}
