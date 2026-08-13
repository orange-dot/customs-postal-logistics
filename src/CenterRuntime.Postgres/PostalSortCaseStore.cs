using System.Text.Json;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Postgres;

public sealed class PostalSortCaseStore(IDbContextFactory<CenterRuntimeDbContext> contextFactory)
{
    public async Task<IReadOnlyList<PostalSortCase>> LoadControllerOccupiedAsync(
        string lineId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.PostalSortCases.AsNoTracking()
            .Where(row => row.LineId == lineId && row.ControllerSlotOccupied)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = rows.Select(row => row.PostalSortCaseId).ToArray();
        var history = await context.PostalRecognitionHistory.AsNoTracking()
            .Where(row => ids.Contains(row.PostalSortCaseId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var episodes = await context.PostalControlEpisodes.AsNoTracking()
            .Where(row => ids.Contains(row.PostalSortCaseId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(row => PostalSortCaseMapper.FromEntity(
            row,
            history.Where(item => item.PostalSortCaseId == row.PostalSortCaseId).ToArray(),
            episodes.Where(item => item.PostalSortCaseId == row.PostalSortCaseId).ToArray())).ToArray();
    }

    public async Task<bool> AdvancePhysicalEffectAsync(
        Guid effectId,
        long ownerEpoch,
        PostalPhysicalEffectStatus expected,
        PostalPhysicalEffectStatus next,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var effect = await context.PostalPhysicalEffects.SingleOrDefaultAsync(
            row => row.EffectId == effectId,
            cancellationToken).ConfigureAwait(false);
        if (effect is null || effect.OwnerEpoch != ownerEpoch || effect.Status != expected.ToString())
        {
            return false;
        }
        effect.Status = next.ToString();
        effect.UpdatedAt = at;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<PostalAdmissionResult> AdmitAsync(
        string lineId,
        PostalSortCase sortCase,
        DateTimeOffset admittedAt,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        var existing = await context.PostalSortCases.AsNoTracking().SingleOrDefaultAsync(
            row => row.HandlingCaseId == sortCase.HandlingCaseId.Value && row.TransitId == sortCase.TransitId.Value,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return existing.PostalSortCaseId == sortCase.Id.Value && existing.RouteIntentId == sortCase.RouteIntentId.Value
                ? new PostalAdmissionResult(PostalAdmissionDisposition.Idempotent, "handling case and transit were already admitted")
                : new PostalAdmissionResult(PostalAdmissionDisposition.Conflict, "handling case and transit are bound to another postal case");
        }

        var line = await context.LineAggregates.AsNoTracking().SingleOrDefaultAsync(
            row => row.LineId == lineId, cancellationToken).ConfigureAwait(false);
        if (line is null || line.AggregateRevision != sortCase.SourceLineRevision)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalAdmissionResult(PostalAdmissionDisposition.PrerequisiteRejected, "line revision is missing or stale");
        }
        var lineState = LineAggregateMapper.FromJson(line.SnapshotJson);
        var validTransit = lineState.Transits.TryGetValue(sortCase.TransitId, out var transit) &&
            transit.HandlingCaseId == sortCase.HandlingCaseId &&
            transit.PostalItemIdentifier == sortCase.PostalIdentifier &&
            transit.PhysicalOutcome == PhysicalOutcome.ReleasedHandoffConfirmed;
        var coherentOccupancy = lineState.SurfaceOccupancy.TryGetValue("dp2", out var occupants) &&
            occupants.Count == 1 && occupants.Contains(sortCase.TransitId);
        if (!validTransit || !coherentOccupancy || sortCase.ActiveRestriction ||
            sortCase.RouteProgress != RouteProgress.NotSelected || sortCase.PhysicalOutcome != PostalPhysicalOutcome.None)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalAdmissionResult(PostalAdmissionDisposition.PrerequisiteRejected, "released handoff or postal-surface occupancy prerequisite failed");
        }
        if (await context.PostalSortCases.AsNoTracking().AnyAsync(
                row => row.LineId == lineId && row.ControllerSlotOccupied,
                cancellationToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalAdmissionResult(PostalAdmissionDisposition.ControllerOccupied, "postal controller capacity-one slot is occupied");
        }

        context.PostalSortCases.Add(PostalSortCaseMapper.NewEntity(lineId, sortCase, admittedAt));
        AddMissingEpisodes(context, sortCase, []);
        context.PostalEventHistory.Add(new PostalEventHistoryEntity
        {
            PostalSortCaseId = sortCase.Id.Value,
            AggregateRevision = sortCase.AggregateRevision,
            Kind = "ReleasedHandoffAdmitted",
            PayloadJson = JsonSerializer.Serialize(new { lineId, transitId = sortCase.TransitId.Value }),
            OccurredAt = admittedAt,
        });
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new PostalAdmissionResult(PostalAdmissionDisposition.Admitted, "released handoff admitted");
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalAdmissionResult(PostalAdmissionDisposition.Conflict, "concurrent admission or controller capacity conflict");
        }
    }

    public async Task<PostalSortCase?> LoadAsync(PostalSortCaseId caseId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.PostalSortCases.AsNoTracking().SingleOrDefaultAsync(
            item => item.PostalSortCaseId == caseId.Value, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }
        var history = await context.PostalRecognitionHistory.AsNoTracking()
            .Where(item => item.PostalSortCaseId == caseId.Value)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var episodes = await context.PostalControlEpisodes.AsNoTracking()
            .Where(item => item.PostalSortCaseId == caseId.Value)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return PostalSortCaseMapper.FromEntity(row, history, episodes);
    }

    public async Task<PostalTransitionResult> CommitAsync(
        long expectedAggregateRevision,
        PostalTransition transition,
        DateTimeOffset committedAt,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.PostalSortCases.SingleOrDefaultAsync(
            item => item.PostalSortCaseId == transition.Snapshot.Id.Value,
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalTransitionResult(PostalTransitionDisposition.NotFound, 0);
        }
        if (row.AggregateRevision != expectedAggregateRevision ||
            transition.Snapshot.AggregateRevision != checked(expectedAggregateRevision + 1))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalTransitionResult(PostalTransitionDisposition.RevisionConflict, row.AggregateRevision);
        }
        PostalSortCaseMapper.Apply(row, transition.Snapshot, committedAt);
        var knownObservations = await context.PostalRecognitionHistory.AsNoTracking()
            .Where(item => item.PostalSortCaseId == row.PostalSortCaseId)
            .Select(item => item.ObservationId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var observation in transition.Snapshot.RecognitionHistory.Where(
            item => !knownObservations.Contains(item.ObservationId.Value)))
        {
            context.PostalRecognitionHistory.Add(new PostalRecognitionHistoryEntity
            {
                PostalSortCaseId = row.PostalSortCaseId,
                ObservationId = observation.ObservationId.Value,
                Outcome = observation.Outcome.ToString(),
                ExceptionReason = observation.ExceptionReason.ToString(),
                PostalDeviceEpoch = observation.PostalDeviceEpoch,
                SourceSequence = observation.SourceSequence,
                SourceTime = observation.SourceTime,
                PayloadJson = JsonSerializer.Serialize(observation),
            });
        }
        var knownEpisodes = await context.PostalControlEpisodes.AsNoTracking()
            .Where(item => item.PostalSortCaseId == row.PostalSortCaseId)
            .Select(item => item.Episode)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        AddMissingEpisodes(context, transition.Snapshot, knownEpisodes);
        foreach (var domainEvent in transition.Events)
        {
            context.PostalEventHistory.Add(new PostalEventHistoryEntity
            {
                PostalSortCaseId = row.PostalSortCaseId,
                AggregateRevision = transition.Snapshot.AggregateRevision,
                Kind = domainEvent.Kind,
                PayloadJson = JsonSerializer.Serialize(new { value = domainEvent.Payload }),
                OccurredAt = domainEvent.OccurredAt,
            });
        }
        foreach (var effect in transition.PhysicalEffects)
        {
            context.PostalPhysicalEffects.Add(ToEntity(row.LineId, effect, committedAt));
        }
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new PostalTransitionResult(PostalTransitionDisposition.Committed, transition.Snapshot.AggregateRevision);
    }

    private static PostalPhysicalEffectEntity ToEntity(string lineId, PostalPhysicalEffect effect, DateTimeOffset at) => new()
    {
        EffectId = effect.EffectId,
        LineId = lineId,
        PostalSortCaseId = effect.PostalSortCaseId.Value,
        RouteIntentId = effect.RouteIntentId.Value,
        HandlingCaseId = effect.HandlingCaseId.Value,
        TransitId = effect.TransitId.Value,
        CaseRevision = effect.CaseRevision,
        OwnerEpoch = effect.OwnerEpoch,
        CommandSequence = effect.CommandSequence,
        EffectHash = PostalSortControl.EffectHash(effect),
        PayloadHash = effect.PayloadHash,
        ContractProfileId = effect.ContractProfileId,
        ContractProfileVersion = effect.ContractProfileVersion,
        ContractProfileDigest = effect.ContractProfileDigest,
        ExpectedSnapshotRevision = effect.ExpectedSnapshotRevision,
        ExpectedPort = effect.ExpectedPort.Value,
        IsExceptionRoute = effect.IsExceptionRoute,
        Status = effect.Status.ToString(),
        UpdatedAt = at,
    };

    private static void AddMissingEpisodes(
        CenterRuntimeDbContext context,
        PostalSortCase sortCase,
        IReadOnlyCollection<int> knownEpisodes)
    {
        foreach (var episode in sortCase.ControlEpisodes.Where(item => !knownEpisodes.Contains(item.Episode)))
        {
            context.PostalControlEpisodes.Add(new PostalControlEpisodeEntity
            {
                PostalSortCaseId = sortCase.Id.Value,
                Episode = episode.Episode,
                Kind = episode.Kind,
                Reason = episode.Reason,
                RetrievalRequired = episode.RetrievalRequired,
                OpenedAt = episode.OpenedAt,
            });
        }
    }
}
