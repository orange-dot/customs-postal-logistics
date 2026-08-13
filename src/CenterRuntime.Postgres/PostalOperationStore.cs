using CustomsPostalLogistics.PostalSorting.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Postgres;

public sealed class PostalOperationStore(IDbContextFactory<CenterRuntimeDbContext> contextFactory)
{
    public async Task<PostalOperationLedgerResult> RecordRequestAsync(
        PostalOperationId operationId,
        PostalSortCaseId caseId,
        RouteIntentId routeIntentId,
        PostalOperationKind kind,
        string payloadHash,
        long ownerEpoch,
        ulong postalDeviceEpoch,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (payloadHash.Length != 64 || ownerEpoch <= 0)
        {
            throw new ArgumentException("Postal operation idempotency fields are invalid.", nameof(payloadHash));
        }
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.PostalOperations.AsNoTracking().SingleOrDefaultAsync(
            row => row.OperationId == operationId.Value,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal) || existing.OwnerEpoch != ownerEpoch)
            {
                return new PostalOperationLedgerResult(
                    PostalOperationDisposition.Conflict,
                    PostalOperationStatus.Conflict,
                    existing.PostalDeviceEpoch,
                    "operation ID was reused with another payload hash or owner epoch");
            }
            if (existing.PostalDeviceEpoch != postalDeviceEpoch)
            {
                return new PostalOperationLedgerResult(
                    PostalOperationDisposition.DeviceEpochChanged,
                    PostalOperationStatus.Unknown,
                    existing.PostalDeviceEpoch,
                    "operation belongs to another postal device epoch");
            }
            return new PostalOperationLedgerResult(
                PostalOperationDisposition.Replay,
                Enum.Parse<PostalOperationStatus>(existing.Status),
                existing.PostalDeviceEpoch,
                "same idempotency tuple replayed");
        }
        context.PostalOperations.Add(new PostalOperationEntity
        {
            OperationId = operationId.Value,
            PostalSortCaseId = caseId.Value,
            RouteIntentId = routeIntentId.Value,
            OperationKind = kind.ToString(),
            PayloadHash = payloadHash,
            OwnerEpoch = ownerEpoch,
            PostalDeviceEpoch = postalDeviceEpoch,
            Status = nameof(PostalOperationStatus.NotSeen),
            UpdatedAt = at,
        });
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new PostalOperationLedgerResult(
                PostalOperationDisposition.Recorded,
                PostalOperationStatus.NotSeen,
                postalDeviceEpoch,
                "operation request recorded before dispatch");
        }
        catch (DbUpdateException)
        {
            return new PostalOperationLedgerResult(
                PostalOperationDisposition.Conflict,
                PostalOperationStatus.Conflict,
                postalDeviceEpoch,
                "concurrent operation ID conflict");
        }
    }

    public async Task<PostalOperationLedgerResult> RecordObservationAsync(
        PostalOperationId operationId,
        PostalOperationStatus status,
        string detail,
        ulong postalDeviceEpoch,
        ulong sourceSequence,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var operation = await context.PostalOperations.SingleOrDefaultAsync(
            row => row.OperationId == operationId.Value,
            cancellationToken).ConfigureAwait(false);
        if (operation is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalOperationLedgerResult(
                PostalOperationDisposition.NotFound,
                PostalOperationStatus.Unknown,
                postalDeviceEpoch,
                "operation was not recorded before observation");
        }
        if (operation.PostalDeviceEpoch == 0 && !await context.PostalOperationEvents.AsNoTracking()
                .AnyAsync(row => row.OperationId == operationId.Value, cancellationToken).ConfigureAwait(false))
        {
            operation.PostalDeviceEpoch = postalDeviceEpoch;
        }
        else if (operation.PostalDeviceEpoch != postalDeviceEpoch)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PostalOperationLedgerResult(
                PostalOperationDisposition.DeviceEpochChanged,
                PostalOperationStatus.Unknown,
                operation.PostalDeviceEpoch,
                "postal device epoch changed before observation");
        }
        var existing = await context.PostalOperationEvents.AsNoTracking().SingleOrDefaultAsync(
            row => row.OperationId == operationId.Value &&
                row.PostalDeviceEpoch == postalDeviceEpoch && row.SourceSequence == sourceSequence,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return existing.Status == status.ToString() && existing.Detail == detail
                ? new PostalOperationLedgerResult(PostalOperationDisposition.Replay, status, postalDeviceEpoch, detail)
                : new PostalOperationLedgerResult(PostalOperationDisposition.Conflict, PostalOperationStatus.Conflict, postalDeviceEpoch, "source observation conflict");
        }
        operation.Status = status.ToString();
        operation.UpdatedAt = at;
        context.PostalOperationEvents.Add(new PostalOperationEventEntity
        {
            OperationId = operationId.Value,
            Status = status.ToString(),
            Detail = detail,
            PostalDeviceEpoch = postalDeviceEpoch,
            SourceSequence = sourceSequence,
            OccurredAt = at,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new PostalOperationLedgerResult(PostalOperationDisposition.Recorded, status, postalDeviceEpoch, detail);
    }
}
