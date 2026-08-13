using System.Text.Json;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using CustomsPostalLogistics.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CenterRuntime.Postgres;

public sealed class PostalAuthorizationStore(IDbContextFactory<CenterRuntimeDbContext> contextFactory)
{
    public async Task<PostalAuthorizationResult> AuthorizeAndClaimAsync(
        PostalAuthorizationRequest request,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        var ownerMatches = await context.LineOwners.AsNoTracking().AnyAsync(
            owner => owner.LineId == request.LineId && owner.OwnerEpoch == request.ExpectedOwnerEpoch,
            cancellationToken).ConfigureAwait(false);
        if (!ownerMatches)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Result(PostalAuthorizationDisposition.OwnershipLost);
        }
        var line = await context.LineAggregates.SingleOrDefaultAsync(
            row => row.LineId == request.LineId, cancellationToken).ConfigureAwait(false);
        var sortCase = await context.PostalSortCases.SingleOrDefaultAsync(
            row => row.PostalSortCaseId == request.PostalSortCaseId.Value,
            cancellationToken).ConfigureAwait(false);
        if (sortCase is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Result(PostalAuthorizationDisposition.CaseNotFound);
        }
        if (line is null || line.AggregateRevision != request.ExpectedLineRevision ||
            sortCase.AggregateRevision != request.ExpectedCaseRevision)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Result(PostalAuthorizationDisposition.RevisionConflict, line, sortCase);
        }
        if (sortCase.ActiveRestriction)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Result(PostalAuthorizationDisposition.ActiveRestriction, line, sortCase);
        }
        if (sortCase.RouteIntentId != request.RouteIntentId.Value ||
            sortCase.RouteProgress != nameof(RouteProgress.PhysicalEffectPending))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Result(PostalAuthorizationDisposition.EffectInvalid, line, sortCase);
        }
        if (!sortCase.IsExceptionRoute && !await PinnedPlanIsDispatchableAsync(
                context, sortCase, request.CurrentTopologyDigest, request.At, cancellationToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Result(PostalAuthorizationDisposition.PlanInvalid, line, sortCase);
        }
        var effect = await context.PostalPhysicalEffects.SingleOrDefaultAsync(
            row => row.EffectId == request.EffectId,
            cancellationToken).ConfigureAwait(false);
        if (effect is null || effect.PostalSortCaseId != sortCase.PostalSortCaseId ||
            effect.RouteIntentId != sortCase.RouteIntentId || effect.CaseRevision != sortCase.AggregateRevision ||
            effect.OwnerEpoch != request.ExpectedOwnerEpoch ||
            effect.Status != nameof(PostalPhysicalEffectStatus.Pending) ||
            effect.ContractProfileId != "synthetic-integrated-postal-line-v3" || effect.ContractProfileVersion != 3)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Result(PostalAuthorizationDisposition.EffectInvalid, line, sortCase);
        }

        var newLineRevision = checked(line.AggregateRevision + 1);
        var lineSnapshot = LineAggregateMapper.FromJson(line.SnapshotJson) with
        {
            AggregateRevision = newLineRevision,
            LineOwnerEpoch = request.ExpectedOwnerEpoch,
        };
        line.AggregateRevision = newLineRevision;
        line.LineOwnerEpoch = request.ExpectedOwnerEpoch;
        line.SnapshotJson = LineAggregateMapper.ToJson(lineSnapshot);
        line.UpdatedAt = request.At;
        var newCaseRevision = checked(sortCase.AggregateRevision + 1);
        sortCase.RouteProgress = nameof(RouteProgress.DispatchAuthorized);
        sortCase.AggregateRevision = newCaseRevision;
        sortCase.UpdatedAt = request.At;
        effect.Status = nameof(PostalPhysicalEffectStatus.Claimed);
        effect.ClaimedAt = request.At;
        effect.UpdatedAt = request.At;
        context.RuntimeEvents.Add(new RuntimeEventEntity
        {
            LineId = request.LineId,
            AggregateRevision = newLineRevision,
            Kind = "PostalDispatchAuthorized",
            Payload = JsonSerializer.Serialize(new
            {
                postalSortCaseId = sortCase.PostalSortCaseId,
                routeIntentId = sortCase.RouteIntentId,
                effectId = effect.EffectId,
                effect.PayloadHash,
            }),
            OccurredAt = request.At,
        });
        context.PostalEventHistory.Add(new PostalEventHistoryEntity
        {
            PostalSortCaseId = sortCase.PostalSortCaseId,
            AggregateRevision = newCaseRevision,
            Kind = "PostalDispatchAuthorized",
            PayloadJson = JsonSerializer.Serialize(new { effectId = effect.EffectId }),
            OccurredAt = request.At,
        });
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new PostalAuthorizationResult(
                PostalAuthorizationDisposition.AuthorizedAndClaimed,
                newLineRevision,
                newCaseRevision,
                ToDomain(effect));
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Result(PostalAuthorizationDisposition.RevisionConflict, line, sortCase);
        }
        catch (Exception error) when (SerializationFailure(error))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Result(PostalAuthorizationDisposition.RevisionConflict, line, sortCase);
        }
    }

    private static async Task<bool> PinnedPlanIsDispatchableAsync(
        CenterRuntimeDbContext context,
        PostalSortCaseEntity sortCase,
        string currentTopologyDigest,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (sortCase.PinnedCenterProfileId is null || sortCase.PinnedPlanId is null ||
            sortCase.PinnedPlanVersion is null || sortCase.PinnedPlanChecksum is null ||
            !string.Equals(sortCase.PinnedTopologyDigest, currentTopologyDigest, StringComparison.Ordinal))
        {
            return false;
        }
        var plan = await context.SortPlans.AsNoTracking().SingleOrDefaultAsync(
            row => row.CenterProfileId == sortCase.PinnedCenterProfileId &&
                row.PlanId == sortCase.PinnedPlanId && row.PlanVersion == sortCase.PinnedPlanVersion,
            cancellationToken).ConfigureAwait(false);
        if (plan is null || !string.Equals(plan.Checksum, sortCase.PinnedPlanChecksum, StringComparison.Ordinal) ||
            at < plan.EffectiveFrom || at >= plan.ExpiresAt ||
            !string.Equals(plan.TopologyDigest, currentTopologyDigest, StringComparison.Ordinal))
        {
            return false;
        }
        var status = await context.SortPlanStatusEvents.AsNoTracking()
            .Where(row => row.CenterProfileId == sortCase.PinnedCenterProfileId &&
                row.PlanId == sortCase.PinnedPlanId && row.PlanVersion == sortCase.PinnedPlanVersion)
            .OrderByDescending(row => row.Id)
            .Select(row => row.Status)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return status == nameof(SortPlanStatus.Published);
    }

    private static PostalAuthorizationResult Result(
        PostalAuthorizationDisposition disposition,
        LineAggregateEntity? line = null,
        PostalSortCaseEntity? sortCase = null) => new(
        disposition,
        line?.AggregateRevision ?? 0,
        sortCase?.AggregateRevision ?? 0,
        null);

    private static bool SerializationFailure(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres && postgres.SqlState == PostgresErrorCodes.SerializationFailure)
            {
                return true;
            }
            if (current.InnerException is null)
            {
                return false;
            }
        }
        return false;
    }

    private static PostalPhysicalEffect ToDomain(PostalPhysicalEffectEntity row) => new(
        row.EffectId,
        row.PayloadHash,
        new PostalSortCaseId(row.PostalSortCaseId),
        new RouteIntentId(row.RouteIntentId),
        new HandlingCaseId(row.HandlingCaseId),
        new TransitId(row.TransitId),
        row.CaseRevision,
        row.OwnerEpoch,
        row.CommandSequence,
        row.ContractProfileId,
        row.ContractProfileVersion,
        row.ContractProfileDigest,
        row.ExpectedSnapshotRevision,
        new PhysicalSortPort(row.ExpectedPort),
        row.IsExceptionRoute,
        Enum.Parse<PostalPhysicalEffectStatus>(row.Status));
}
