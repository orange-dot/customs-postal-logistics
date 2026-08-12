using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Postgres;

public union InboxPutOutcome(InboxAccepted, InboxReplay, InboxConflict);

public sealed record InboxAccepted;

public sealed record InboxReplay(string ResultJson);

public sealed record InboxConflict;

public sealed class InboxStore(IDbContextFactory<CenterRuntimeDbContext> contextFactory)
{
    public async Task<InboxPutOutcome> PutAsync(
        string sourceIdentity,
        string contractVersion,
        string messageId,
        string payloadHash,
        string resultJson,
        DateTimeOffset receivedAt,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.InboxMessages.AsNoTracking().SingleOrDefaultAsync(
            message => message.SourceIdentity == sourceIdentity &&
                message.ContractVersion == contractVersion &&
                message.MessageId == messageId,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing.PayloadHash == payloadHash
                ? new InboxReplay(existing.ResultJson)
                : new InboxConflict();
        }

        context.InboxMessages.Add(new InboxMessageEntity
        {
            SourceIdentity = sourceIdentity,
            ContractVersion = contractVersion,
            MessageId = messageId,
            PayloadHash = payloadHash,
            ResultJson = resultJson,
            ReceivedAt = receivedAt,
        });
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new InboxAccepted();
        }
        catch (DbUpdateException)
        {
            context.ChangeTracker.Clear();
            var raced = await context.InboxMessages.AsNoTracking().SingleAsync(
                message => message.SourceIdentity == sourceIdentity &&
                    message.ContractVersion == contractVersion &&
                    message.MessageId == messageId,
                cancellationToken).ConfigureAwait(false);
            return raced.PayloadHash == payloadHash
                ? new InboxReplay(raced.ResultJson)
                : new InboxConflict();
        }
    }
}
