using System.Collections.Immutable;
using System.Data.Common;
using CenterRuntime.Postgres;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using CustomsPostalLogistics.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

internal static class PostalPostgresChecks
{
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-08-12T12:00:00+00:00");
    private const string TopologyDigest = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string V3ProfileDigest = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";

    public static async Task RunAsync(
        string connectionString,
        DbContextOptions<CenterRuntimeDbContext> options,
        CancellationToken cancellationToken)
    {
        var factory = new PooledDbContextFactory<CenterRuntimeDbContext>(options);
        var canonical = SortPlanCanonicalizer.ParseAndCanonicalize(
            await File.ReadAllBytesAsync("contracts/postal/fixtures/local-sort-plan-v1.json", cancellationToken));
        var reviewed = new ReviewedCenterProfile(
            "synthetic-center-v3",
            TopologyDigest,
            new PhysicalSortPort(63),
            [new PhysicalSortPort(7), new PhysicalSortPort(8)]);
        var plans = new SortPlanStore(factory);
        var imported = await plans.ImportAsync(canonical, reviewed, At, cancellationToken);
        Check(imported.Disposition == SortPlanImportDisposition.Imported, "fresh plan import must append Published");
        var duplicate = await plans.ImportAsync(canonical, reviewed, At, cancellationToken);
        Check(duplicate.Disposition == SortPlanImportDisposition.Idempotent, "same plan key/checksum must be idempotent");

        var conflictJson = canonical.CanonicalJson.Replace("\"physicalPort\":7", "\"physicalPort\":8", StringComparison.Ordinal);
        var conflictCanonical = SortPlanCanonicalizer.ParseAndCanonicalize(System.Text.Encoding.UTF8.GetBytes(conflictJson));
        var conflict = await plans.ImportAsync(conflictCanonical, reviewed, At, cancellationToken);
        Check(conflict.Disposition == SortPlanImportDisposition.Conflict, "same plan key with another checksum must conflict");
        var overlapJson = canonical.CanonicalJson
            .Replace("\"planId\":\"local-primary\"", "\"planId\":\"local-overlap\"", StringComparison.Ordinal)
            .Replace("\"planVersion\":\"2026.09\"", "\"planVersion\":\"2026.09-overlap\"", StringComparison.Ordinal);
        var overlap = await plans.ImportAsync(
            SortPlanCanonicalizer.ParseAndCanonicalize(System.Text.Encoding.UTF8.GetBytes(overlapJson)),
            reviewed,
            At,
            cancellationToken);
        Check(overlap.Disposition == SortPlanImportDisposition.Overlap, "plan intervals must not overlap within center profile scope");
        var mismatch = await plans.ImportAsync(
            canonical,
            reviewed with { TopologyDigest = new string('e', 64) },
            At,
            cancellationToken);
        Check(mismatch.Disposition == SortPlanImportDisposition.TopologyMismatch, "unreviewed topology must fail closed");

        await CheckDatabasePortConstraintAsync(options, cancellationToken);

        await using var first = await PostalFixture.CreateAsync(factory, connectionString, canonical, "postal-a", cancellationToken);
        await CheckCausalInboxAsync(factory, first, cancellationToken);
        await CheckOperationLedgerAsync(factory, first, cancellationToken);
        var authorizations = new PostalAuthorizationStore(factory);
        var request = Authorization(first);
        var claims = await Task.WhenAll(
            authorizations.AuthorizeAndClaimAsync(request, cancellationToken),
            authorizations.AuthorizeAndClaimAsync(request, cancellationToken));
        Check(claims.Count(result => result.Disposition == PostalAuthorizationDisposition.AuthorizedAndClaimed) == 1,
            "concurrent line-mailbox claim must authorize exactly one physical effect");
        Check(claims.Count(result => result.Disposition != PostalAuthorizationDisposition.AuthorizedAndClaimed) == 1,
            "losing concurrent claimant must receive an explicit rejection");
        var winner = claims.Single(result => result.Disposition == PostalAuthorizationDisposition.AuthorizedAndClaimed);
        Check(winner.ClaimedEffect is { Status: PostalPhysicalEffectStatus.Claimed },
            "atomic authorization must return only the already-claimed effect");

        var restrictionStore = new PostalRestrictionStore(factory);
        var afterClaimMessage = RestrictionMessage(first, winner.CaseRevision, "restriction-after-claim");
        var afterClaim = await restrictionStore.ObserveAsync(afterClaimMessage, "customs-late-hold", At, cancellationToken);
        Check(afterClaim is { Disposition: PostalCausalInboxDisposition.Accepted, RetrievalRequired: true },
            "restriction committed after claim must append RetrievalRequired");
        var firstReloaded = await new PostalSortCaseStore(factory).LoadAsync(first.Case.Id, cancellationToken);
        Check(firstReloaded is { PhysicalOutcome: PostalPhysicalOutcome.None } &&
            firstReloaded.ControlEpisodes.Any(episode => episode.RetrievalRequired),
            "late restriction must preserve physical history and append a control episode");

        await CheckControllerCapacityAsync(factory, first, cancellationToken);

        await using var second = await PostalFixture.CreateAsync(factory, connectionString, canonical, "postal-b", cancellationToken);
        var beforeClaimMessage = RestrictionMessage(second, second.Case.AggregateRevision, "restriction-before-claim");
        var beforeClaim = await restrictionStore.ObserveAsync(beforeClaimMessage, "customs-pre-dispatch-hold", At, cancellationToken);
        Check(beforeClaim is { RetrievalRequired: false, CancelledPendingEffects: 1 },
            "restriction before claim must cancel the positive pending effect without retrieval");
        var blocked = await authorizations.AuthorizeAndClaimAsync(
            Authorization(second) with { ExpectedCaseRevision = beforeClaim.CaseRevision },
            cancellationToken);
        Check(blocked.Disposition == PostalAuthorizationDisposition.ActiveRestriction,
            "restriction linearized before claim must prevent dispatch");

        var revoked = await plans.RevokeAsync(
            canonical.Document.CenterProfileId,
            canonical.Document.PlanId,
            canonical.Document.PlanVersion,
            canonical.Checksum,
            "emergency-disable",
            At,
            cancellationToken);
        Check(revoked.Disposition == SortPlanRevokeDisposition.Revoked, "emergency revoke must append Revoked");
        var revokedAgain = await plans.RevokeAsync(
            canonical.Document.CenterProfileId,
            canonical.Document.PlanId,
            canonical.Document.PlanVersion,
            canonical.Checksum,
            "repeat",
            At,
            cancellationToken);
        Check(revokedAgain.Disposition == SortPlanRevokeDisposition.AlreadyRevoked, "revocation replay must be idempotent");
        var reimport = await plans.ImportAsync(canonical, reviewed, At, cancellationToken);
        Check(reimport.Disposition == SortPlanImportDisposition.Idempotent, "revoked version must not be reactivated by import");

        await using var third = await PostalFixture.CreateAsync(factory, connectionString, canonical, "postal-c", cancellationToken);
        var revokedClaim = await authorizations.AuthorizeAndClaimAsync(Authorization(third), cancellationToken);
        Check(revokedClaim.Disposition == PostalAuthorizationDisposition.PlanInvalid,
            "effect claim must recheck latest pinned plan status");
        var expiredClaim = await authorizations.AuthorizeAndClaimAsync(
            Authorization(third) with { At = canonical.Document.ExpiresAt }, cancellationToken);
        Check(expiredClaim.Disposition == PostalAuthorizationDisposition.PlanInvalid,
            "[effectiveFrom, expiresAt) must fail closed at expiry");

        await CheckAppendOnlyAsync(options, cancellationToken);
        await CheckSlice4UpgradeAsync(connectionString, cancellationToken);
    }

    private static async Task CheckCausalInboxAsync(
        IDbContextFactory<CenterRuntimeDbContext> factory,
        PostalFixture fixture,
        CancellationToken cancellationToken)
    {
        var mailbox = new PostalMailboxStore(factory);
        var message = new PostalCausalMessage(
            "causal-" + Guid.NewGuid().ToString("N"),
            new string('a', 64),
            nameof(PostalRouteEffectRequested),
            fixture.Case.AggregateRevision + 1,
            fixture.Case.Id,
            fixture.Case.RouteIntentId,
            fixture.Case.AggregateRevision,
            "{}");
        var accepted = await mailbox.PutAsync(message, At, cancellationToken);
        var replay = await mailbox.PutAsync(message, At, cancellationToken);
        var conflict = await mailbox.PutAsync(message with { CanonicalHash = new string('b', 64) }, At, cancellationToken);
        var stale = await mailbox.PutAsync(
            message with
            {
                MessageId = message.MessageId + "-stale",
                CausalPredecessorRevision = message.CausalPredecessorRevision - 1,
            },
            At,
            cancellationToken);
        Check(accepted.Disposition == PostalCausalInboxDisposition.Accepted &&
            replay.Disposition == PostalCausalInboxDisposition.Replay &&
            conflict.Disposition == PostalCausalInboxDisposition.Conflict &&
            stale.Disposition == PostalCausalInboxDisposition.StalePredecessor,
            "causal inbox must distinguish accept, replay, hash conflict, and stale predecessor");
    }

    private static async Task CheckOperationLedgerAsync(
        IDbContextFactory<CenterRuntimeDbContext> factory,
        PostalFixture fixture,
        CancellationToken cancellationToken)
    {
        var operations = new PostalOperationStore(factory);
        var operationId = new PostalOperationId("prepare-" + Guid.NewGuid().ToString("N"));
        var hash = new string('c', 64);
        var recorded = await operations.RecordRequestAsync(
            operationId, fixture.Case.Id, fixture.Case.RouteIntentId, PostalOperationKind.PreparePostalRoute,
            hash, fixture.Lease.Epoch, 10, At, cancellationToken);
        var replay = await operations.RecordRequestAsync(
            operationId, fixture.Case.Id, fixture.Case.RouteIntentId, PostalOperationKind.PreparePostalRoute,
            hash, fixture.Lease.Epoch, 10, At, cancellationToken);
        var conflict = await operations.RecordRequestAsync(
            operationId, fixture.Case.Id, fixture.Case.RouteIntentId, PostalOperationKind.PreparePostalRoute,
            new string('d', 64), fixture.Lease.Epoch, 10, At, cancellationToken);
        var observed = await operations.RecordObservationAsync(
            operationId, PostalOperationStatus.Accepted, "prepared", 10, 1, At, cancellationToken);
        var epochChanged = await operations.RecordObservationAsync(
            operationId, PostalOperationStatus.Accepted, "prepared", 11, 2, At, cancellationToken);
        Check(recorded.Disposition == PostalOperationDisposition.Recorded &&
            replay.Disposition == PostalOperationDisposition.Replay &&
            conflict.Disposition == PostalOperationDisposition.Conflict &&
            observed.Status == PostalOperationStatus.Accepted &&
            epochChanged.Disposition == PostalOperationDisposition.DeviceEpochChanged,
            "postal operation ledger must enforce tuple idempotency and device epoch correlation");
    }

    private static async Task CheckControllerCapacityAsync(
        IDbContextFactory<CenterRuntimeDbContext> factory,
        PostalFixture fixture,
        CancellationToken cancellationToken)
    {
        var transitions = new TransitionStore(factory);
        var state = await transitions.LoadAsync(fixture.LineId, cancellationToken)
            ?? throw new InvalidOperationException("line state missing");
        var secondTransitId = new TransitId(fixture.LineId + "-second");
        var secondHandlingCase = new HandlingCaseId(Guid.NewGuid());
        var secondIdentifier = new PostalItemIdentifier("s10", "RR" + Guid.NewGuid().ToString("N")[..9].ToUpperInvariant() + "RS");
        var secondTransit = new TransitState(
            secondTransitId,
            secondHandlingCase,
            secondIdentifier,
            TransitRoute.ImportContinuation,
            "dp2",
            XrayOwnershipPhase.MainLineReturned,
            true,
            true,
            true,
            CustomsDisposition.ReleaseReady,
            1,
            PhysicalOutcome.ReleasedHandoffConfirmed);
        var moved = state with
        {
            Transits = state.Transits.SetItem(secondTransitId, secondTransit),
            SurfaceOccupancy = state.SurfaceOccupancy.SetItem("dp2", ImmutableHashSet.Create(secondTransitId)),
        };
        var committed = await transitions.CommitAsync(new TransitionRequest(
            fixture.LineId,
            state.AggregateRevision,
            fixture.Lease.Epoch,
            moved,
            [new DomainEvent("PostalSurfaceOccupantChanged", secondTransitId.Value, At)],
            []), At, cancellationToken);
        Check(committed is TransitionCommitted(var revision) && revision == state.AggregateRevision + 1,
            "line must durably observe second postal-surface occupant");
        var facts = new PostalAdmissionFacts(
            secondHandlingCase,
            secondTransitId,
            secondIdentifier,
            true,
            true,
            true,
            1,
            secondTransitId,
            false,
            true,
            state.AggregateRevision + 1);
        var candidate = PostalSortControl.Admit(
            facts,
            new PostalSortCaseId(Guid.NewGuid()),
            new RouteIntentId(Guid.NewGuid()),
            At).Case ?? throw new InvalidOperationException("second case setup failed");
        var result = await new PostalSortCaseStore(factory).AdmitAsync(
            fixture.LineId, candidate, At, cancellationToken);
        Check(result.Disposition == PostalAdmissionDisposition.ControllerOccupied,
            "second case must remain blocked until controller clear confirmation");
    }

    private static async Task CheckDatabasePortConstraintAsync(
        DbContextOptions<CenterRuntimeDbContext> options,
        CancellationToken cancellationToken)
    {
        await using var context = new CenterRuntimeDbContext(options);
        try
        {
            await context.Database.ExecuteSqlRawAsync("""
                INSERT INTO sort_plan_entries
                    (center_profile_id, topology_digest, plan_id, plan_version, routing_code, logical_destination, physical_port)
                VALUES
                    ('synthetic-center-v3', 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb',
                     'local-primary', '2026.09', 'INVALID-PORT', 'invalid', 99);
                """, cancellationToken);
            throw new InvalidOperationException("database accepted an unreviewed sort-plan port");
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            Check(!string.IsNullOrWhiteSpace(error.ConstraintName),
                "unreviewed port rejection must name its database constraint");
        }
    }

    private static async Task CheckAppendOnlyAsync(
        DbContextOptions<CenterRuntimeDbContext> options,
        CancellationToken cancellationToken)
    {
        await using var context = new CenterRuntimeDbContext(options);
        try
        {
            await context.Database.ExecuteSqlRawAsync(
                "UPDATE sort_plan_status_events SET reason = 'rewritten' WHERE id = (SELECT min(id) FROM sort_plan_status_events)",
                cancellationToken);
            throw new InvalidOperationException("append-only plan history accepted an update");
        }
        catch (PostgresException error) when (error.SqlState == "55000")
        {
            Check(error.MessageText.Contains("append-only", StringComparison.Ordinal),
                "history mutation must be rejected by the append-only trigger");
        }
    }

    private static async Task CheckSlice4UpgradeAsync(string connectionString, CancellationToken cancellationToken)
    {
        var source = new NpgsqlConnectionStringBuilder(connectionString);
        var databaseName = "cpl_upgrade_" + Guid.NewGuid().ToString("N");
        var adminBuilder = new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres", Pooling = false };
        await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await admin.OpenAsync(cancellationToken);
            await using var create = admin.CreateCommand();
            create.CommandText = $"CREATE DATABASE \"{databaseName}\"";
            await create.ExecuteNonQueryAsync(cancellationToken);
        }
        try
        {
            source.Database = databaseName;
            source.Pooling = false;
            var upgradeOptions = new DbContextOptionsBuilder<CenterRuntimeDbContext>()
                .UseNpgsql(source.ConnectionString)
                .Options;
            await using (var slice4 = new CenterRuntimeDbContext(upgradeOptions))
            {
                var migrator = slice4.GetService<IMigrator>();
                await migrator.MigrateAsync("20260811210224_InitialSlice4", cancellationToken);
                await slice4.Database.ExecuteSqlRawAsync("""
                    INSERT INTO pending_effects
                        (effect_id, line_id, owner_epoch, command_sequence, payload_hash, command_kind,
                         transit_id, expected_snapshot_revision, status, is_physical, claimed_at, updated_at)
                    VALUES
                        ('10000000-0000-0000-0000-000000000001', 'upgrade-line', 1, 1, 'pending-hash', 'Dp2Release',
                         'upgrade-transit', 1, 'Pending', true, NULL, now()),
                        ('10000000-0000-0000-0000-000000000002', 'upgrade-line', 1, 2, 'confirmed-hash', 'Dp2Release',
                         'upgrade-transit', 1, 'Confirmed', true, now(), now());
                    """, cancellationToken);
                await migrator.MigrateAsync(null, cancellationToken);
            }
            await using var upgraded = new NpgsqlConnection(source.ConnectionString);
            await upgraded.OpenAsync(cancellationToken);
            var pending = await ScalarAsync<string>(upgraded, "SELECT status FROM pending_effects WHERE command_sequence = 1", cancellationToken);
            var confirmed = await ScalarAsync<string>(upgraded, "SELECT status FROM pending_effects WHERE command_sequence = 2", cancellationToken);
            var profile = await ScalarAsync<string>(upgraded, "SELECT contract_profile_id FROM pending_effects WHERE command_sequence = 1", cancellationToken);
            var version = await ScalarAsync<int>(upgraded, "SELECT contract_profile_version FROM pending_effects WHERE command_sequence = 1", cancellationToken);
            Check(pending == "ReconciliationRequired" && confirmed == "Confirmed" &&
                profile == "synthetic-integrated-line-v2" && version == 2,
                "Slice 4 upgrade must preserve Confirmed and quarantine nonterminal v2 effects with explicit provenance");
        }
        finally
        {
            await using var admin = new NpgsqlConnection(adminBuilder.ConnectionString);
            await admin.OpenAsync(cancellationToken);
            await using var drop = admin.CreateCommand();
            drop.CommandText = $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)";
            await drop.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task<T> ScalarAsync<T>(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is T typed ? typed : (T)Convert.ChangeType(value!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static PostalAuthorizationRequest Authorization(PostalFixture fixture) => new(
        fixture.LineId,
        fixture.Case.Id,
        fixture.Case.RouteIntentId,
        fixture.Effect.EffectId,
        fixture.Lease.Epoch,
        ExpectedLineRevision: 1,
        ExpectedCaseRevision: fixture.Case.AggregateRevision,
        CurrentTopologyDigest: TopologyDigest,
        At);

    private static PostalCausalMessage RestrictionMessage(PostalFixture fixture, long predecessor, string suffix) => new(
        suffix + "-" + Guid.NewGuid().ToString("N"),
        new string('f', 64),
        nameof(PostalRestrictionObserved),
        predecessor + 1,
        fixture.Case.Id,
        fixture.Case.RouteIntentId,
        predecessor,
        "{}");

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    internal sealed class PostalFixture(
        string lineId,
        LineLease lease,
        PostalSortCase sortCase,
        PostalPhysicalEffect effect) : IAsyncDisposable
    {
        public string LineId { get; } = lineId;
        public LineLease Lease { get; } = lease;
        public PostalSortCase Case { get; } = sortCase;
        public PostalPhysicalEffect Effect { get; } = effect;

        public static async Task<PostalFixture> CreateAsync(
            IDbContextFactory<CenterRuntimeDbContext> factory,
            string connectionString,
            SortPlanCanonicalForm canonical,
            string suffix,
            CancellationToken cancellationToken)
        {
            var lineId = suffix + "-" + Guid.NewGuid().ToString("N");
            var acquisition = await LineLease.AcquireAsync(
                connectionString, lineId, "postal-check", TimeProvider.System,
                TimeSpan.FromMilliseconds(100), cancellationToken);
            var lease = acquisition switch
            {
                LineLeaseAcquired(var acquired) => acquired,
                LineLeaseUnavailable => throw new InvalidOperationException("postal fixture lease unavailable"),
            };
            try
            {
                var transitId = new TransitId(lineId + "-transit");
                var handlingCaseId = new HandlingCaseId(Guid.NewGuid());
                var postalIdentifier = new PostalItemIdentifier("s10", "RR" + Guid.NewGuid().ToString("N")[..9].ToUpperInvariant() + "RS");
                var transit = new TransitState(
                    transitId,
                    handlingCaseId,
                    postalIdentifier,
                    TransitRoute.ImportContinuation,
                    "dp2",
                    XrayOwnershipPhase.MainLineReturned,
                    true,
                    true,
                    true,
                    CustomsDisposition.ReleaseReady,
                    1,
                    PhysicalOutcome.ReleasedHandoffConfirmed);
                var line = LineAggregate.Starting(lineId, lease.Epoch) with
                {
                    Mode = LineOperationalMode.Operational,
                    Transits = ImmutableDictionary<TransitId, TransitState>.Empty.Add(transitId, transit),
                    SurfaceOccupancy = ImmutableDictionary<string, ImmutableHashSet<TransitId>>.Empty
                        .Add("dp2", ImmutableHashSet.Create(transitId)),
                };
                var lineCommit = await new TransitionStore(factory).CommitAsync(new TransitionRequest(
                    lineId,
                    0,
                    lease.Epoch,
                    line,
                    [new DomainEvent("ReleasedHandoffConfirmed", transitId.Value, At)],
                    []), At, cancellationToken);
                Check(lineCommit is TransitionCommitted(1), "postal fixture line prerequisite must commit");

                var facts = new PostalAdmissionFacts(
                    handlingCaseId,
                    transitId,
                    postalIdentifier,
                    true,
                    true,
                    true,
                    1,
                    transitId,
                    false,
                    true,
                    1);
                var admitted = PostalSortControl.Admit(
                    facts,
                    new PostalSortCaseId(Guid.NewGuid()),
                    new RouteIntentId(Guid.NewGuid()),
                    At).Case ?? throw new InvalidOperationException("postal fixture admission decision failed");
                var cases = new PostalSortCaseStore(factory);
                var admission = await cases.AdmitAsync(lineId, admitted, At, cancellationToken);
                Check(admission.Disposition == PostalAdmissionDisposition.Admitted, "postal fixture admission must persist");

                var entry = canonical.Document.Entries.Single(item => item.RoutingCode == new PostalRoutingCode("RS-BG"));
                var pinned = new PinnedSortPlanSnapshot(
                    canonical.Document.CenterProfileId,
                    canonical.Document.TopologyDigest,
                    canonical.Document.PlanId,
                    canonical.Document.PlanVersion,
                    canonical.Checksum,
                    canonical.Document.EffectiveFrom,
                    canonical.Document.ExpiresAt,
                    SortPlanStatus.Published,
                    entry.RoutingCode,
                    entry.LogicalDestination,
                    entry.PhysicalPort);
                var observation = new RecognitionObservation(
                    new ReadObservationId(Guid.NewGuid()),
                    RecognitionOutcome.Recognized,
                    postalIdentifier,
                    entry.RoutingCode,
                    10,
                    1,
                    At);
                var selected = PostalSortControl.SelectRoute(
                    admitted,
                    observation,
                    new PostalPlanSelection(pinned, new PhysicalSortPort(63), TopologyDigest, At),
                    At).Transition ?? throw new InvalidOperationException("route selection failed");
                Check((await cases.CommitAsync(admitted.AggregateRevision, selected, At, cancellationToken)).Disposition == PostalTransitionDisposition.Committed,
                    "selected route must persist");
                var prepared = PostalSortControl.RecordPrepareAccepted(selected.Snapshot, 10, 2, At);
                Check((await cases.CommitAsync(selected.Snapshot.AggregateRevision, prepared, At, cancellationToken)).Disposition == PostalTransitionDisposition.Committed,
                    "prepare acceptance must persist separately from physical outcome");
                var requested = PostalSortControl.RequestPhysicalEffect(
                    prepared.Snapshot,
                    new PostalEffectIdentity(
                        Guid.NewGuid(),
                        new string('c', 64),
                        lease.Epoch,
                        50,
                        "synthetic-integrated-postal-line-v3",
                        3,
                        V3ProfileDigest,
                        42),
                    At);
                Check((await cases.CommitAsync(prepared.Snapshot.AggregateRevision, requested, At, cancellationToken)).Disposition == PostalTransitionDisposition.Committed,
                    "postal physical effect provenance must persist before claim");
                return new PostalFixture(lineId, lease, requested.Snapshot, requested.PhysicalEffects.Single());
            }
            catch
            {
                await lease.DisposeAsync();
                throw;
            }
        }

        public ValueTask DisposeAsync() => Lease.DisposeAsync();
    }
}
