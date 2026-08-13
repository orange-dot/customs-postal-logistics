using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Postgres;

public sealed class PostalEvidenceStore(IDbContextFactory<CenterRuntimeDbContext> contextFactory)
{
    public async Task<PostalEvidence?> LoadAsync(Guid caseId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var sortCase = await context.PostalSortCases.AsNoTracking().SingleOrDefaultAsync(
            row => row.PostalSortCaseId == caseId,
            cancellationToken).ConfigureAwait(false);
        if (sortCase is null)
        {
            return null;
        }
        var recognition = await context.PostalRecognitionHistory.AsNoTracking()
            .Where(row => row.PostalSortCaseId == caseId)
            .OrderByDescending(row => row.Id)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var effect = await context.PostalPhysicalEffects.AsNoTracking()
            .Where(row => row.PostalSortCaseId == caseId)
            .OrderByDescending(row => row.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var prepare = await LatestOperationStatusAsync(context, caseId, "PreparePostalRoute", cancellationToken)
            .ConfigureAwait(false);
        var clear = await LatestOperationStatusAsync(context, caseId, "ClearPostalRoute", cancellationToken)
            .ConfigureAwait(false);
        var planStatus = sortCase.PinnedCenterProfileId is null || sortCase.PinnedPlanId is null ||
            sortCase.PinnedPlanVersion is null
            ? null
            : await context.SortPlanStatusEvents.AsNoTracking()
                .Where(row => row.CenterProfileId == sortCase.PinnedCenterProfileId &&
                    row.PlanId == sortCase.PinnedPlanId && row.PlanVersion == sortCase.PinnedPlanVersion)
                .OrderByDescending(row => row.Id)
                .Select(row => row.Status)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var retrievalRequired = await context.PostalControlEpisodes.AsNoTracking().AnyAsync(
            row => row.PostalSortCaseId == caseId && row.RetrievalRequired,
            cancellationToken).ConfigureAwait(false);
        var events = await context.PostalEventHistory.AsNoTracking()
            .Where(row => row.PostalSortCaseId == caseId)
            .OrderBy(row => row.Id)
            .Select(row => new PostalDurableEvent(
                row.Id,
                row.AggregateRevision,
                row.Kind,
                row.PayloadJson,
                row.OccurredAt))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new PostalEvidence(
            new PostalDurableProjection(
                sortCase.PostalSortCaseId,
                sortCase.RouteIntentId,
                sortCase.AggregateRevision,
                sortCase.RecognitionOutcome,
                sortCase.ExceptionReason,
                sortCase.RouteProgress,
                sortCase.PhysicalOutcome,
                recognition is null
                    ? null
                    : $"{recognition.Outcome}:{recognition.PostalDeviceEpoch}:{recognition.SourceSequence}",
                sortCase.PinnedCenterProfileId is null
                    ? null
                    : $"{sortCase.PinnedCenterProfileId}/{sortCase.PinnedPlanId}/{sortCase.PinnedPlanVersion}",
                sortCase.PinnedPlanChecksum,
                planStatus,
                sortCase.LogicalDestination,
                sortCase.ExpectedPort,
                sortCase.ObservedPort,
                prepare,
                clear,
                !sortCase.ControllerSlotOccupied,
                retrievalRequired,
                effect?.Status,
                effect?.ContractProfileId ?? string.Empty,
                effect?.ContractProfileVersion ?? 0,
                effect?.ContractProfileDigest ?? string.Empty),
            events);
    }

    private static async Task<string?> LatestOperationStatusAsync(
        CenterRuntimeDbContext context,
        Guid caseId,
        string kind,
        CancellationToken cancellationToken) => await context.PostalOperations.AsNoTracking()
        .Where(row => row.PostalSortCaseId == caseId && row.OperationKind == kind)
        .OrderByDescending(row => row.UpdatedAt)
        .Select(row => row.Status)
        .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
}
