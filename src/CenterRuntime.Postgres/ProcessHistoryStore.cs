using System.Collections.Immutable;
using System.Text.Json;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.Shared.Contracts;
using CustomsPostalLogistics.Xray.Contracts;
using CustomsPostalLogistics.Xray.Runtime;
using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Postgres;

public union DurableWriteOutcome(DurableWriteAccepted, DurableWriteReplay, DurableWriteConflict);

public sealed record DurableWriteAccepted;

public sealed record DurableWriteReplay;

public sealed record DurableWriteConflict;

public sealed class ProcessHistoryStore(IDbContextFactory<CenterRuntimeDbContext> contextFactory)
{
    public async Task<long?> LoadLastXrayDeviceEpochAsync(
        string lineId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.XrayOperations.AsNoTracking()
            .Where(operation => operation.LineId == lineId)
            .OrderByDescending(operation => operation.UpdatedAt)
            .Select(operation => (long?)operation.DeviceEpoch)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RecordRegistrationSnapshotAsync(
        string lineId,
        long sourceRevision,
        DateTimeOffset snapshotAt,
        string payloadJson,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.RegistrationSnapshots.Add(new RegistrationSnapshotEntity
        {
            LineId = lineId,
            SourceRevision = sourceRevision,
            SnapshotAt = snapshotAt,
            PayloadJson = payloadJson,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<DurableWriteOutcome> RecordXrayOperationAsync(
        string lineId,
        XrayOperationRecord operation,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.XrayOperations.SingleOrDefaultAsync(
            row => row.OperationId == operation.OperationId.Value,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.PayloadHash != operation.PayloadHash ||
                existing.OperationKind != operation.OperationKind.ToString() ||
                existing.TransitId != operation.TransitId.Value)
            {
                return new DurableWriteConflict();
            }
            existing.Status = operation.Status.ToString();
            existing.DeviceEpoch = operation.DeviceEpoch;
            existing.UpdatedAt = at;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new DurableWriteReplay();
        }

        context.XrayOperations.Add(new XrayOperationEntity
        {
            OperationId = operation.OperationId.Value,
            LineId = lineId,
            TransitId = operation.TransitId.Value,
            PayloadHash = operation.PayloadHash,
            DeviceEpoch = operation.DeviceEpoch,
            LineOwnerEpoch = operation.LineOwnerEpoch,
            OperationKind = operation.OperationKind.ToString(),
            Status = operation.Status.ToString(),
            UpdatedAt = at,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new DurableWriteAccepted();
    }

    public async Task<DurableWriteOutcome> AppendCustomsStatementAsync(
        CustomsStatement statement,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.CustomsStatements.AsNoTracking().SingleOrDefaultAsync(
            row => row.StatementId == statement.StatementId,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Matches(existing, statement) ? new DurableWriteReplay() : new DurableWriteConflict();
        }

        context.CustomsStatements.Add(new CustomsStatementEntity
        {
            StatementId = statement.StatementId,
            HandlingCaseId = statement.HandlingCaseId.Value,
            SourceSequence = statement.SourceSequence,
            Source = statement.Source.ToString(),
            Kind = statement.Kind.ToString(),
            RequirementId = statement.RequirementId,
            EvidenceVersion = statement.EvidenceVersion,
            Episode = statement.Episode,
            SupersedesStatementId = statement.SupersedesStatementId,
            OccurredAt = statement.OccurredAt,
        });
        if (statement.Kind is CustomsStatementKind.Hold or CustomsStatementKind.Inspection)
        {
            context.CustomsRequirements.Add(new CustomsRequirementEntity
            {
                HandlingCaseId = statement.HandlingCaseId.Value,
                RequirementId = statement.RequirementId,
                EvidenceVersion = statement.EvidenceVersion,
                Episode = statement.Episode,
                Active = true,
            });
        }
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new DurableWriteAccepted();
    }

    public async Task<DurableWriteOutcome> RecordManualResolutionAsync(
        ManualResolution resolution,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (await context.ManualResolutions.AnyAsync(
                row => row.ResolutionId == resolution.ResolutionId,
                cancellationToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new DurableWriteReplay();
        }

        context.ManualResolutions.Add(new ManualResolutionEntity
        {
            ResolutionId = resolution.ResolutionId,
            HandlingCaseId = resolution.HandlingCaseId.Value,
            ScopeJson = JsonSerializer.Serialize(resolution.Scope.Select(scope => new
            {
                requirementId = scope.RequirementId,
                evidenceVersion = scope.EvidenceVersion,
            })),
            OccurredAt = resolution.OccurredAt,
        });
        foreach (var scope in resolution.Scope)
        {
            var requirements = await context.CustomsRequirements
                .Where(row => row.HandlingCaseId == resolution.HandlingCaseId.Value &&
                    row.RequirementId == scope.RequirementId &&
                    row.EvidenceVersion == scope.EvidenceVersion &&
                    row.Active)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var requirement in requirements)
            {
                requirement.Active = false;
            }
        }
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new DurableWriteAccepted();
    }

    public async Task<CustomsHistory> LoadCustomsHistoryAsync(CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.CustomsStatements.AsNoTracking()
            .OrderBy(row => row.SourceSequence)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var history = CustomsHistory.Empty;
        foreach (var row in rows)
        {
            history = CustomsControl.Append(history, new CustomsStatement(
                row.StatementId,
                new HandlingCaseId(row.HandlingCaseId),
                row.SourceSequence,
                Enum.Parse<CustomsStatementSource>(row.Source),
                Enum.Parse<CustomsStatementKind>(row.Kind),
                row.RequirementId,
                row.EvidenceVersion,
                row.Episode,
                row.SupersedesStatementId,
                row.OccurredAt));
        }
        var resolutions = await context.ManualResolutions.AsNoTracking()
            .OrderBy(row => row.OccurredAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in resolutions)
        {
            using var document = JsonDocument.Parse(row.ScopeJson);
            var scope = document.RootElement.EnumerateArray()
                .Select(item => (
                    item.GetProperty("requirementId").GetString()
                        ?? throw new InvalidOperationException("Resolution requirement identity is missing."),
                    item.GetProperty("evidenceVersion").GetString()
                        ?? throw new InvalidOperationException("Resolution evidence version is missing.")))
                .ToImmutableHashSet();
            history = CustomsControl.Resolve(history, new ManualResolution(
                row.ResolutionId,
                new HandlingCaseId(row.HandlingCaseId),
                scope,
                row.OccurredAt));
        }
        return history;
    }

    private static bool Matches(CustomsStatementEntity row, CustomsStatement statement) =>
        row.HandlingCaseId == statement.HandlingCaseId.Value &&
        row.SourceSequence == statement.SourceSequence &&
        row.Source == statement.Source.ToString() &&
        row.Kind == statement.Kind.ToString() &&
        row.RequirementId == statement.RequirementId &&
        row.EvidenceVersion == statement.EvidenceVersion &&
        row.Episode == statement.Episode &&
        row.SupersedesStatementId == statement.SupersedesStatementId;
}
