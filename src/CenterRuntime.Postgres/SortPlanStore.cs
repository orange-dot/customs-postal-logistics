using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CenterRuntime.Postgres;

public sealed class SortPlanStore(IDbContextFactory<CenterRuntimeDbContext> contextFactory)
{
    public async Task<bool> IsPublishedPlanReadyAsync(
        string centerProfileId,
        string topologyDigest,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var plans = await context.SortPlans.AsNoTracking()
            .Where(row => row.CenterProfileId == centerProfileId && row.TopologyDigest == topologyDigest &&
                row.EffectiveFrom <= at && row.ExpiresAt > at)
            .Select(row => new { row.PlanId, row.PlanVersion })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var plan in plans)
        {
            var status = await context.SortPlanStatusEvents.AsNoTracking()
                .Where(row => row.CenterProfileId == centerProfileId && row.PlanId == plan.PlanId &&
                    row.PlanVersion == plan.PlanVersion)
                .OrderByDescending(row => row.Id)
                .Select(row => row.Status)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (status == nameof(SortPlanStatus.Published))
            {
                return true;
            }
        }
        return false;
    }

    public async Task<ResolvedPostalPlan> ResolveAsync(
        string centerProfileId,
        PostalRoutingCode routingCode,
        string currentTopologyDigest,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var profile = await context.CenterProfiles.AsNoTracking().SingleOrDefaultAsync(
            row => row.CenterProfileId == centerProfileId,
            cancellationToken).ConfigureAwait(false);
        if (profile is null || !string.Equals(profile.TopologyDigest, currentTopologyDigest, StringComparison.Ordinal))
        {
            return new ResolvedPostalPlan(null, new PhysicalSortPort(profile?.ExceptionPort ?? 63), currentTopologyDigest, "topology-mismatch");
        }
        var candidates = await context.SortPlans.AsNoTracking()
            .Where(row => row.CenterProfileId == centerProfileId &&
                row.TopologyDigest == currentTopologyDigest && row.EffectiveFrom <= at && row.ExpiresAt > at)
            .Join(
                context.SortPlanEntries.AsNoTracking().Where(entry => entry.RoutingCode == routingCode.Value),
                plan => new { plan.CenterProfileId, plan.PlanId, plan.PlanVersion },
                entry => new { entry.CenterProfileId, entry.PlanId, entry.PlanVersion },
                (plan, entry) => new { Plan = plan, Entry = entry })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var candidate in candidates)
        {
            var status = await context.SortPlanStatusEvents.AsNoTracking()
                .Where(row => row.CenterProfileId == candidate.Plan.CenterProfileId &&
                    row.PlanId == candidate.Plan.PlanId && row.PlanVersion == candidate.Plan.PlanVersion)
                .OrderByDescending(row => row.Id)
                .Select(row => row.Status)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (status != nameof(SortPlanStatus.Published))
            {
                continue;
            }
            return new ResolvedPostalPlan(
                new PinnedSortPlanSnapshot(
                    candidate.Plan.CenterProfileId,
                    candidate.Plan.TopologyDigest,
                    new SortPlanId(candidate.Plan.PlanId),
                    new SortPlanVersion(candidate.Plan.PlanVersion),
                    candidate.Plan.Checksum,
                    candidate.Plan.EffectiveFrom,
                    candidate.Plan.ExpiresAt,
                    SortPlanStatus.Published,
                    new PostalRoutingCode(candidate.Entry.RoutingCode),
                    new LogicalSortDestination(candidate.Entry.LogicalDestination),
                    new PhysicalSortPort(candidate.Entry.PhysicalPort)),
                new PhysicalSortPort(profile.ExceptionPort),
                profile.TopologyDigest,
                "ready");
        }
        return new ResolvedPostalPlan(null, new PhysicalSortPort(profile.ExceptionPort), profile.TopologyDigest, "plan-or-route-unavailable");
    }

    public async Task<SortPlanImportResult> ImportAsync(
        SortPlanCanonicalForm canonical,
        ReviewedCenterProfile reviewedProfile,
        DateTimeOffset importedAt,
        CancellationToken cancellationToken)
    {
        var document = canonical.Document;
        if (!string.Equals(document.CenterProfileId, reviewedProfile.CenterProfileId, StringComparison.Ordinal) ||
            !string.Equals(document.TopologyDigest, reviewedProfile.TopologyDigest, StringComparison.Ordinal) ||
            document.Entries.Any(entry => !reviewedProfile.PlannedPorts.Contains(entry.PhysicalPort)))
        {
            return new SortPlanImportResult(
                SortPlanImportDisposition.TopologyMismatch,
                canonical.Checksum,
                "plan topology digest or physical port is not part of the reviewed center profile");
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        var profile = await context.CenterProfiles.SingleOrDefaultAsync(
            row => row.CenterProfileId == reviewedProfile.CenterProfileId,
            cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            profile = new CenterProfileEntity
            {
                CenterProfileId = reviewedProfile.CenterProfileId,
                TopologyDigest = reviewedProfile.TopologyDigest,
                ExceptionPort = reviewedProfile.ExceptionPort.Value,
                ReviewedAt = importedAt,
            };
            context.CenterProfiles.Add(profile);
            foreach (var port in reviewedProfile.PlannedPorts.Distinct())
            {
                context.CenterProfilePorts.Add(new CenterProfilePortEntity
                {
                    CenterProfileId = reviewedProfile.CenterProfileId,
                    TopologyDigest = reviewedProfile.TopologyDigest,
                    PhysicalPort = port.Value,
                });
            }
        }
        else if (!string.Equals(profile.TopologyDigest, reviewedProfile.TopologyDigest, StringComparison.Ordinal) ||
            profile.ExceptionPort != reviewedProfile.ExceptionPort.Value)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new SortPlanImportResult(
                SortPlanImportDisposition.TopologyMismatch,
                canonical.Checksum,
                "reviewed center profile identity was reused with another topology");
        }

        var existing = await context.SortPlans.SingleOrDefaultAsync(
            row => row.CenterProfileId == document.CenterProfileId &&
                row.PlanId == document.PlanId.Value &&
                row.PlanVersion == document.PlanVersion.Value,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return string.Equals(existing.Checksum, canonical.Checksum, StringComparison.Ordinal)
                ? new SortPlanImportResult(SortPlanImportDisposition.Idempotent, canonical.Checksum, "same key and checksum already imported")
                : new SortPlanImportResult(SortPlanImportDisposition.Conflict, canonical.Checksum, "same plan key has another checksum");
        }

        context.SortPlans.Add(new SortPlanEntity
        {
            CenterProfileId = document.CenterProfileId,
            TopologyDigest = document.TopologyDigest,
            PlanId = document.PlanId.Value,
            PlanVersion = document.PlanVersion.Value,
            Checksum = canonical.Checksum,
            SchemaVersion = document.SchemaVersion,
            EffectiveFrom = document.EffectiveFrom,
            ExpiresAt = document.ExpiresAt,
            ImportedAt = importedAt,
        });
        foreach (var entry in document.Entries)
        {
            context.SortPlanEntries.Add(new SortPlanEntryEntity
            {
                CenterProfileId = document.CenterProfileId,
                TopologyDigest = document.TopologyDigest,
                PlanId = document.PlanId.Value,
                PlanVersion = document.PlanVersion.Value,
                RoutingCode = entry.RoutingCode.Value,
                LogicalDestination = entry.LogicalDestination.Value,
                PhysicalPort = entry.PhysicalPort.Value,
            });
        }
        context.SortPlanStatusEvents.Add(new SortPlanStatusEventEntity
        {
            CenterProfileId = document.CenterProfileId,
            PlanId = document.PlanId.Value,
            PlanVersion = document.PlanVersion.Value,
            Checksum = canonical.Checksum,
            Status = nameof(SortPlanStatus.Published),
            Reason = "local-import",
            OccurredAt = importedAt,
        });
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SortPlanImportResult(SortPlanImportDisposition.Imported, canonical.Checksum, "published");
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.ExclusionViolation)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new SortPlanImportResult(SortPlanImportDisposition.Overlap, canonical.Checksum, "effective interval overlaps the center profile scope");
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException postgres &&
            postgres.SqlState == PostgresErrorCodes.ExclusionViolation)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new SortPlanImportResult(SortPlanImportDisposition.Overlap, canonical.Checksum, "effective interval overlaps the center profile scope");
        }
    }

    public async Task<SortPlanRevokeResult> RevokeAsync(
        string centerProfileId,
        SortPlanId planId,
        SortPlanVersion planVersion,
        string checksum,
        string reason,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var plan = await context.SortPlans.AsNoTracking().SingleOrDefaultAsync(
            row => row.CenterProfileId == centerProfileId &&
                row.PlanId == planId.Value && row.PlanVersion == planVersion.Value,
            cancellationToken).ConfigureAwait(false);
        if (plan is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new SortPlanRevokeResult(SortPlanRevokeDisposition.NotFound, "sort plan key was not imported");
        }
        if (!string.Equals(plan.Checksum, checksum, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new SortPlanRevokeResult(SortPlanRevokeDisposition.ChecksumMismatch, "sort plan checksum does not match");
        }
        var lastStatus = await context.SortPlanStatusEvents.AsNoTracking()
            .Where(row => row.CenterProfileId == centerProfileId &&
                row.PlanId == planId.Value && row.PlanVersion == planVersion.Value)
            .OrderByDescending(row => row.Id)
            .Select(row => row.Status)
            .FirstAsync(cancellationToken).ConfigureAwait(false);
        if (lastStatus == nameof(SortPlanStatus.Revoked))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new SortPlanRevokeResult(SortPlanRevokeDisposition.AlreadyRevoked, "revocation already recorded");
        }
        context.SortPlanStatusEvents.Add(new SortPlanStatusEventEntity
        {
            CenterProfileId = centerProfileId,
            PlanId = planId.Value,
            PlanVersion = planVersion.Value,
            Checksum = checksum,
            Status = nameof(SortPlanStatus.Revoked),
            Reason = string.IsNullOrWhiteSpace(reason) ? "emergency-disable" : reason.Trim(),
            OccurredAt = occurredAt,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SortPlanRevokeResult(SortPlanRevokeDisposition.Revoked, "revocation appended");
    }
}
