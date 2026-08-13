using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Postgres;

public sealed class PostalMailboxStore(IDbContextFactory<CenterRuntimeDbContext> contextFactory)
{
    public async Task<PostalCausalInboxResult> PutAsync(
        PostalCausalMessage message,
        DateTimeOffset receivedAt,
        CancellationToken cancellationToken)
    {
        Validate(message);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        var existing = await context.PostalCausalInbox.AsNoTracking().SingleOrDefaultAsync(
            item => item.MessageId == message.MessageId,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return string.Equals(existing.CanonicalHash, message.CanonicalHash, StringComparison.Ordinal)
                ? new PostalCausalInboxResult(PostalCausalInboxDisposition.Replay, existing.ResultJson)
                : new PostalCausalInboxResult(PostalCausalInboxDisposition.Conflict, "{}" );
        }
        var sortCase = await context.PostalSortCases.AsNoTracking().SingleOrDefaultAsync(
            item => item.PostalSortCaseId == message.PostalSortCaseId.Value,
            cancellationToken).ConfigureAwait(false);
        if (sortCase is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalCausalInboxResult(PostalCausalInboxDisposition.CaseNotFound, "{}");
        }
        if (sortCase.RouteIntentId != message.RouteIntentId.Value ||
            message.SourceAggregateRevision <= message.CausalPredecessorRevision)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalCausalInboxResult(PostalCausalInboxDisposition.InconsistentCausality, "{}");
        }
        if (sortCase.AggregateRevision != message.CausalPredecessorRevision)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalCausalInboxResult(PostalCausalInboxDisposition.StalePredecessor, "{}");
        }
        context.PostalCausalInbox.Add(new PostalCausalInboxEntity
        {
            MessageId = message.MessageId,
            CanonicalHash = message.CanonicalHash,
            MessageKind = message.MessageKind,
            SourceAggregateRevision = message.SourceAggregateRevision,
            PostalSortCaseId = message.PostalSortCaseId.Value,
            RouteIntentId = message.RouteIntentId.Value,
            CausalPredecessorRevision = message.CausalPredecessorRevision,
            ResultJson = message.ResultJson,
            ReceivedAt = receivedAt,
        });
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new PostalCausalInboxResult(PostalCausalInboxDisposition.Accepted, message.ResultJson);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalCausalInboxResult(PostalCausalInboxDisposition.Conflict, "{}");
        }
    }

    private static void Validate(PostalCausalMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.MessageId) || message.CanonicalHash.Length != 64 ||
            string.IsNullOrWhiteSpace(message.MessageKind) || message.SourceAggregateRevision <= 0 ||
            message.CausalPredecessorRevision < 0)
        {
            throw new ArgumentException("Causal mailbox message fields are invalid.", nameof(message));
        }
    }
}
