using System.Text.Json;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Postgres;

public sealed class PostalRestrictionStore(IDbContextFactory<CenterRuntimeDbContext> contextFactory)
{
    public async Task<PostalRestrictionCommitResult> ObserveAsync(
        PostalCausalMessage message,
        string restrictionCode,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (message.MessageKind != nameof(PostalRestrictionObserved) || string.IsNullOrWhiteSpace(restrictionCode))
        {
            throw new ArgumentException("Restriction mailbox input is invalid.", nameof(message));
        }
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        var existing = await context.PostalCausalInbox.AsNoTracking().SingleOrDefaultAsync(
            row => row.MessageId == message.MessageId,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return existing.CanonicalHash == message.CanonicalHash
                ? new PostalRestrictionCommitResult(
                    PostalCausalInboxDisposition.Replay,
                    existing.CausalPredecessorRevision + 1,
                    existing.ResultJson.Contains("retrievalRequired\":true", StringComparison.Ordinal),
                    0,
                    existing.ResultJson)
                : new PostalRestrictionCommitResult(PostalCausalInboxDisposition.Conflict, 0, false, 0, "message ID hash conflict");
        }
        var sortCase = await context.PostalSortCases.SingleOrDefaultAsync(
            row => row.PostalSortCaseId == message.PostalSortCaseId.Value,
            cancellationToken).ConfigureAwait(false);
        if (sortCase is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalRestrictionCommitResult(PostalCausalInboxDisposition.CaseNotFound, 0, false, 0, "postal case not found");
        }
        if (sortCase.RouteIntentId != message.RouteIntentId.Value ||
            message.SourceAggregateRevision <= message.CausalPredecessorRevision)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalRestrictionCommitResult(PostalCausalInboxDisposition.InconsistentCausality, sortCase.AggregateRevision, false, 0, "causal tuple mismatch");
        }
        if (sortCase.AggregateRevision != message.CausalPredecessorRevision)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalRestrictionCommitResult(PostalCausalInboxDisposition.StalePredecessor, sortCase.AggregateRevision, false, 0, "causal predecessor is stale");
        }

        var afterDispatch = sortCase.RouteProgress is nameof(RouteProgress.DispatchAuthorized) or
            nameof(RouteProgress.AwaitingReadback) or nameof(RouteProgress.ControllerClearPending) or
            nameof(RouteProgress.ControllerCleared);
        var cancelled = 0;
        if (!afterDispatch)
        {
            var pending = await context.PostalPhysicalEffects
                .Where(row => row.PostalSortCaseId == sortCase.PostalSortCaseId &&
                    !row.IsExceptionRoute && row.Status == nameof(PostalPhysicalEffectStatus.Pending))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var effect in pending)
            {
                effect.Status = nameof(PostalPhysicalEffectStatus.Cancelled);
                effect.UpdatedAt = at;
            }
            cancelled = pending.Count;
            sortCase.RouteProgress = sortCase.ControllerSlotOccupied
                ? nameof(RouteProgress.ControllerClearPending)
                : nameof(RouteProgress.ExceptionSelected);
        }
        else
        {
            var episode = await context.PostalControlEpisodes.AsNoTracking()
                .Where(row => row.PostalSortCaseId == sortCase.PostalSortCaseId)
                .Select(row => (int?)row.Episode)
                .MaxAsync(cancellationToken).ConfigureAwait(false) ?? 0;
            context.PostalControlEpisodes.Add(new PostalControlEpisodeEntity
            {
                PostalSortCaseId = sortCase.PostalSortCaseId,
                Episode = episode + 1,
                Kind = "RetrievalRequired",
                Reason = restrictionCode.Trim(),
                RetrievalRequired = true,
                OpenedAt = at,
            });
        }
        sortCase.ActiveRestriction = true;
        sortCase.AggregateRevision = checked(sortCase.AggregateRevision + 1);
        sortCase.UpdatedAt = at;
        var resultJson = JsonSerializer.Serialize(new
        {
            caseRevision = sortCase.AggregateRevision,
            retrievalRequired = afterDispatch,
            cancelledPendingEffects = cancelled,
        });
        context.PostalCausalInbox.Add(new PostalCausalInboxEntity
        {
            MessageId = message.MessageId,
            CanonicalHash = message.CanonicalHash,
            MessageKind = message.MessageKind,
            SourceAggregateRevision = message.SourceAggregateRevision,
            PostalSortCaseId = message.PostalSortCaseId.Value,
            RouteIntentId = message.RouteIntentId.Value,
            CausalPredecessorRevision = message.CausalPredecessorRevision,
            ResultJson = resultJson,
            ReceivedAt = at,
        });
        context.PostalEventHistory.Add(new PostalEventHistoryEntity
        {
            PostalSortCaseId = sortCase.PostalSortCaseId,
            AggregateRevision = sortCase.AggregateRevision,
            Kind = afterDispatch ? "PostalRetrievalRequired" : "PostalPositiveEffectPrevented",
            PayloadJson = JsonSerializer.Serialize(new { restrictionCode, cancelled }),
            OccurredAt = at,
        });
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new PostalRestrictionCommitResult(
                PostalCausalInboxDisposition.Accepted,
                sortCase.AggregateRevision,
                afterDispatch,
                cancelled,
                resultJson);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalRestrictionCommitResult(
                PostalCausalInboxDisposition.StalePredecessor,
                sortCase.AggregateRevision,
                false,
                0,
                "mailbox order changed concurrently");
        }
    }
}
