using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Postgres;

public sealed class CenterRuntimeDbContext(DbContextOptions<CenterRuntimeDbContext> options) : DbContext(options)
{
    internal DbSet<LineAggregateEntity> LineAggregates => Set<LineAggregateEntity>();
    internal DbSet<LineOwnerEntity> LineOwners => Set<LineOwnerEntity>();
    internal DbSet<XrayOperationEntity> XrayOperations => Set<XrayOperationEntity>();
    internal DbSet<RegistrationSnapshotEntity> RegistrationSnapshots => Set<RegistrationSnapshotEntity>();
    internal DbSet<CustomsStatementEntity> CustomsStatements => Set<CustomsStatementEntity>();
    internal DbSet<CustomsRequirementEntity> CustomsRequirements => Set<CustomsRequirementEntity>();
    internal DbSet<ManualResolutionEntity> ManualResolutions => Set<ManualResolutionEntity>();
    internal DbSet<InboxMessageEntity> InboxMessages => Set<InboxMessageEntity>();
    internal DbSet<PendingEffectEntity> PendingEffects => Set<PendingEffectEntity>();
    internal DbSet<RuntimeEventEntity> RuntimeEvents => Set<RuntimeEventEntity>();
    internal DbSet<CenterProfileEntity> CenterProfiles => Set<CenterProfileEntity>();
    internal DbSet<CenterProfilePortEntity> CenterProfilePorts => Set<CenterProfilePortEntity>();
    internal DbSet<SortPlanEntity> SortPlans => Set<SortPlanEntity>();
    internal DbSet<SortPlanEntryEntity> SortPlanEntries => Set<SortPlanEntryEntity>();
    internal DbSet<SortPlanStatusEventEntity> SortPlanStatusEvents => Set<SortPlanStatusEventEntity>();
    internal DbSet<PostalSortCaseEntity> PostalSortCases => Set<PostalSortCaseEntity>();
    internal DbSet<PostalRecognitionHistoryEntity> PostalRecognitionHistory => Set<PostalRecognitionHistoryEntity>();
    internal DbSet<PostalControlEpisodeEntity> PostalControlEpisodes => Set<PostalControlEpisodeEntity>();
    internal DbSet<PostalOperationEntity> PostalOperations => Set<PostalOperationEntity>();
    internal DbSet<PostalOperationEventEntity> PostalOperationEvents => Set<PostalOperationEventEntity>();
    internal DbSet<PostalCausalInboxEntity> PostalCausalInbox => Set<PostalCausalInboxEntity>();
    internal DbSet<PostalCausalOutboxEntity> PostalCausalOutbox => Set<PostalCausalOutboxEntity>();
    internal DbSet<PostalPhysicalEffectEntity> PostalPhysicalEffects => Set<PostalPhysicalEffectEntity>();
    internal DbSet<PostalEventHistoryEntity> PostalEventHistory => Set<PostalEventHistoryEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LineAggregateEntity>(entity =>
        {
            entity.ToTable("line_aggregates");
            entity.HasKey(row => row.LineId);
            entity.Property(row => row.LineId).HasColumnName("line_id").HasMaxLength(128);
            entity.Property(row => row.AggregateRevision).HasColumnName("aggregate_revision");
            entity.Property(row => row.LineOwnerEpoch).HasColumnName("line_owner_epoch");
            entity.Property(row => row.SnapshotJson).HasColumnName("snapshot_json").HasColumnType("jsonb");
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at");
            entity.Property(row => row.Xmin).HasColumnName("xmin").IsRowVersion();
        });

        modelBuilder.Entity<LineOwnerEntity>(entity =>
        {
            entity.ToTable("line_owners");
            entity.HasKey(row => row.LineId);
            entity.Property(row => row.LineId).HasColumnName("line_id").HasMaxLength(128);
            entity.Property(row => row.OwnerEpoch).HasColumnName("owner_epoch");
            entity.Property(row => row.OwnerInstanceId).HasColumnName("owner_instance_id").HasMaxLength(128);
            entity.Property(row => row.HeartbeatAt).HasColumnName("heartbeat_at");
        });

        modelBuilder.Entity<XrayOperationEntity>(entity =>
        {
            entity.ToTable("xray_operations");
            entity.HasKey(row => row.OperationId);
            entity.Property(row => row.OperationId).HasColumnName("operation_id").HasMaxLength(128);
            entity.Property(row => row.LineId).HasColumnName("line_id").HasMaxLength(128);
            entity.Property(row => row.TransitId).HasColumnName("transit_id").HasMaxLength(128);
            entity.Property(row => row.PayloadHash).HasColumnName("payload_hash").HasMaxLength(128);
            entity.Property(row => row.DeviceEpoch).HasColumnName("device_epoch");
            entity.Property(row => row.LineOwnerEpoch).HasColumnName("line_owner_epoch");
            entity.Property(row => row.OperationKind).HasColumnName("operation_kind").HasMaxLength(32);
            entity.Property(row => row.Status).HasColumnName("status").HasMaxLength(64);
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at");
            entity.HasIndex(row => new { row.LineId, row.TransitId });
        });

        modelBuilder.Entity<RegistrationSnapshotEntity>(entity =>
        {
            entity.ToTable("registration_snapshots");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.LineId).HasColumnName("line_id").HasMaxLength(128);
            entity.Property(row => row.SourceRevision).HasColumnName("source_revision");
            entity.Property(row => row.SnapshotAt).HasColumnName("snapshot_at");
            entity.Property(row => row.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb");
            entity.HasIndex(row => new { row.LineId, row.SourceRevision });
        });

        modelBuilder.Entity<CustomsStatementEntity>(entity =>
        {
            entity.ToTable("customs_statements");
            entity.HasKey(row => row.StatementId);
            entity.Property(row => row.StatementId).HasColumnName("statement_id").HasMaxLength(128);
            entity.Property(row => row.HandlingCaseId).HasColumnName("handling_case_id");
            entity.Property(row => row.SourceSequence).HasColumnName("source_sequence");
            entity.Property(row => row.Source).HasColumnName("source").HasMaxLength(32);
            entity.Property(row => row.Kind).HasColumnName("kind").HasMaxLength(32);
            entity.Property(row => row.RequirementId).HasColumnName("requirement_id").HasMaxLength(128);
            entity.Property(row => row.EvidenceVersion).HasColumnName("evidence_version").HasMaxLength(128);
            entity.Property(row => row.Episode).HasColumnName("episode");
            entity.Property(row => row.SupersedesStatementId).HasColumnName("supersedes_statement_id").HasMaxLength(128);
            entity.Property(row => row.OccurredAt).HasColumnName("occurred_at");
            entity.HasIndex(row => row.SourceSequence).IsUnique();
            entity.HasIndex(row => new { row.HandlingCaseId, row.Episode });
        });

        modelBuilder.Entity<CustomsRequirementEntity>(entity =>
        {
            entity.ToTable("customs_requirements");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.HandlingCaseId).HasColumnName("handling_case_id");
            entity.Property(row => row.RequirementId).HasColumnName("requirement_id").HasMaxLength(128);
            entity.Property(row => row.EvidenceVersion).HasColumnName("evidence_version").HasMaxLength(128);
            entity.Property(row => row.Episode).HasColumnName("episode");
            entity.Property(row => row.Active).HasColumnName("active");
            entity.HasIndex(row => new { row.HandlingCaseId, row.RequirementId, row.EvidenceVersion, row.Episode }).IsUnique();
        });

        modelBuilder.Entity<ManualResolutionEntity>(entity =>
        {
            entity.ToTable("manual_resolutions");
            entity.HasKey(row => row.ResolutionId);
            entity.Property(row => row.ResolutionId).HasColumnName("resolution_id").HasMaxLength(128);
            entity.Property(row => row.HandlingCaseId).HasColumnName("handling_case_id");
            entity.Property(row => row.ScopeJson).HasColumnName("scope_json").HasColumnType("jsonb");
            entity.Property(row => row.OccurredAt).HasColumnName("occurred_at");
        });

        modelBuilder.Entity<InboxMessageEntity>(entity =>
        {
            entity.ToTable("integration_inbox");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.SourceIdentity).HasColumnName("source_identity").HasMaxLength(128);
            entity.Property(row => row.ContractVersion).HasColumnName("contract_version").HasMaxLength(32);
            entity.Property(row => row.MessageId).HasColumnName("message_id").HasMaxLength(128);
            entity.Property(row => row.PayloadHash).HasColumnName("payload_hash").HasMaxLength(128);
            entity.Property(row => row.ResultJson).HasColumnName("result_json").HasColumnType("jsonb");
            entity.Property(row => row.ReceivedAt).HasColumnName("received_at");
            entity.HasIndex(row => new { row.SourceIdentity, row.ContractVersion, row.MessageId }).IsUnique();
        });

        modelBuilder.Entity<PendingEffectEntity>(entity =>
        {
            entity.ToTable("pending_effects");
            entity.HasKey(row => row.EffectId);
            entity.Property(row => row.EffectId).HasColumnName("effect_id");
            entity.Property(row => row.LineId).HasColumnName("line_id").HasMaxLength(128);
            entity.Property(row => row.OwnerEpoch).HasColumnName("owner_epoch");
            entity.Property(row => row.CommandSequence).HasColumnName("command_sequence");
            entity.Property(row => row.PayloadHash).HasColumnName("payload_hash").HasMaxLength(128);
            entity.Property(row => row.CommandKind).HasColumnName("command_kind").HasMaxLength(64);
            entity.Property(row => row.TransitId).HasColumnName("transit_id").HasMaxLength(128);
            entity.Property(row => row.ExpectedSnapshotRevision).HasColumnName("expected_snapshot_revision");
            entity.Property(row => row.Status).HasColumnName("status").HasMaxLength(32);
            entity.Property(row => row.IsPhysical).HasColumnName("is_physical");
            entity.Property(row => row.ContractProfileId).HasColumnName("contract_profile_id").HasMaxLength(128);
            entity.Property(row => row.ContractProfileVersion).HasColumnName("contract_profile_version");
            entity.Property(row => row.ContractProfileDigest).HasColumnName("contract_profile_digest").HasMaxLength(64);
            entity.Property(row => row.ClaimedAt).HasColumnName("claimed_at");
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at");
            entity.HasIndex(row => new { row.LineId, row.OwnerEpoch, row.CommandSequence }).IsUnique();
        });

        modelBuilder.Entity<RuntimeEventEntity>(entity =>
        {
            entity.ToTable("runtime_events");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.LineId).HasColumnName("line_id").HasMaxLength(128);
            entity.Property(row => row.AggregateRevision).HasColumnName("aggregate_revision");
            entity.Property(row => row.Kind).HasColumnName("kind").HasMaxLength(128);
            entity.Property(row => row.Payload).HasColumnName("payload").HasColumnType("jsonb");
            entity.Property(row => row.OccurredAt).HasColumnName("occurred_at");
            entity.HasIndex(row => new { row.LineId, row.AggregateRevision });
        });

        modelBuilder.Entity<CenterProfileEntity>(entity =>
        {
            entity.ToTable("center_profiles");
            entity.HasKey(row => row.CenterProfileId);
            entity.HasAlternateKey(row => new { row.CenterProfileId, row.TopologyDigest });
            entity.Property(row => row.CenterProfileId).HasColumnName("center_profile_id").HasMaxLength(128);
            entity.Property(row => row.TopologyDigest).HasColumnName("topology_digest").HasMaxLength(64);
            entity.Property(row => row.ExceptionPort).HasColumnName("exception_port");
            entity.Property(row => row.ReviewedAt).HasColumnName("reviewed_at");
        });

        modelBuilder.Entity<CenterProfilePortEntity>(entity =>
        {
            entity.ToTable("center_profile_ports");
            entity.HasKey(row => new { row.CenterProfileId, row.TopologyDigest, row.PhysicalPort });
            entity.Property(row => row.CenterProfileId).HasColumnName("center_profile_id").HasMaxLength(128);
            entity.Property(row => row.TopologyDigest).HasColumnName("topology_digest").HasMaxLength(64);
            entity.Property(row => row.PhysicalPort).HasColumnName("physical_port");
            entity.HasOne<CenterProfileEntity>()
                .WithMany()
                .HasForeignKey(row => new { row.CenterProfileId, row.TopologyDigest })
                .HasPrincipalKey(row => new { row.CenterProfileId, row.TopologyDigest })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SortPlanEntity>(entity =>
        {
            entity.ToTable("sort_plans");
            entity.HasKey(row => new { row.CenterProfileId, row.PlanId, row.PlanVersion });
            entity.Property(row => row.CenterProfileId).HasColumnName("center_profile_id").HasMaxLength(128);
            entity.Property(row => row.TopologyDigest).HasColumnName("topology_digest").HasMaxLength(64);
            entity.Property(row => row.PlanId).HasColumnName("plan_id").HasMaxLength(128);
            entity.Property(row => row.PlanVersion).HasColumnName("plan_version").HasMaxLength(128);
            entity.Property(row => row.Checksum).HasColumnName("checksum").HasMaxLength(64);
            entity.Property(row => row.SchemaVersion).HasColumnName("schema_version");
            entity.Property(row => row.EffectiveFrom).HasColumnName("effective_from");
            entity.Property(row => row.ExpiresAt).HasColumnName("expires_at");
            entity.Property(row => row.ImportedAt).HasColumnName("imported_at");
            entity.HasOne<CenterProfileEntity>()
                .WithMany()
                .HasForeignKey(row => new { row.CenterProfileId, row.TopologyDigest })
                .HasPrincipalKey(row => new { row.CenterProfileId, row.TopologyDigest })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(row => row.Checksum);
        });

        modelBuilder.Entity<SortPlanEntryEntity>(entity =>
        {
            entity.ToTable("sort_plan_entries");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.CenterProfileId).HasColumnName("center_profile_id").HasMaxLength(128);
            entity.Property(row => row.TopologyDigest).HasColumnName("topology_digest").HasMaxLength(64);
            entity.Property(row => row.PlanId).HasColumnName("plan_id").HasMaxLength(128);
            entity.Property(row => row.PlanVersion).HasColumnName("plan_version").HasMaxLength(128);
            entity.Property(row => row.RoutingCode).HasColumnName("routing_code").HasMaxLength(128);
            entity.Property(row => row.LogicalDestination).HasColumnName("logical_destination").HasMaxLength(128);
            entity.Property(row => row.PhysicalPort).HasColumnName("physical_port");
            entity.HasIndex(row => new { row.CenterProfileId, row.PlanId, row.PlanVersion, row.RoutingCode }).IsUnique();
            entity.HasOne<SortPlanEntity>()
                .WithMany()
                .HasForeignKey(row => new { row.CenterProfileId, row.PlanId, row.PlanVersion })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<CenterProfilePortEntity>()
                .WithMany()
                .HasForeignKey(row => new { row.CenterProfileId, row.TopologyDigest, row.PhysicalPort })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SortPlanStatusEventEntity>(entity =>
        {
            entity.ToTable("sort_plan_status_events");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.CenterProfileId).HasColumnName("center_profile_id").HasMaxLength(128);
            entity.Property(row => row.PlanId).HasColumnName("plan_id").HasMaxLength(128);
            entity.Property(row => row.PlanVersion).HasColumnName("plan_version").HasMaxLength(128);
            entity.Property(row => row.Checksum).HasColumnName("checksum").HasMaxLength(64);
            entity.Property(row => row.Status).HasColumnName("status").HasMaxLength(32);
            entity.Property(row => row.Reason).HasColumnName("reason").HasMaxLength(256);
            entity.Property(row => row.OccurredAt).HasColumnName("occurred_at");
            entity.HasIndex(row => new { row.CenterProfileId, row.PlanId, row.PlanVersion, row.Id });
            entity.HasOne<SortPlanEntity>()
                .WithMany()
                .HasForeignKey(row => new { row.CenterProfileId, row.PlanId, row.PlanVersion })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PostalSortCaseEntity>(entity =>
        {
            entity.ToTable("postal_sort_cases");
            entity.HasKey(row => row.PostalSortCaseId);
            entity.Property(row => row.PostalSortCaseId).HasColumnName("postal_sort_case_id");
            entity.Property(row => row.LineId).HasColumnName("line_id").HasMaxLength(128);
            entity.Property(row => row.HandlingCaseId).HasColumnName("handling_case_id");
            entity.Property(row => row.TransitId).HasColumnName("transit_id").HasMaxLength(128);
            entity.Property(row => row.PostalIdentifierScheme).HasColumnName("postal_identifier_scheme").HasMaxLength(32);
            entity.Property(row => row.PostalIdentifierValue).HasColumnName("postal_identifier_value").HasMaxLength(256);
            entity.Property(row => row.RouteIntentId).HasColumnName("route_intent_id");
            entity.Property(row => row.RecognitionOutcome).HasColumnName("recognition_outcome").HasMaxLength(32);
            entity.Property(row => row.ExceptionReason).HasColumnName("exception_reason").HasMaxLength(64);
            entity.Property(row => row.RouteProgress).HasColumnName("route_progress").HasMaxLength(64);
            entity.Property(row => row.PhysicalOutcome).HasColumnName("physical_outcome").HasMaxLength(64);
            entity.Property(row => row.PinnedCenterProfileId).HasColumnName("pinned_center_profile_id").HasMaxLength(128);
            entity.Property(row => row.PinnedPlanId).HasColumnName("pinned_plan_id").HasMaxLength(128);
            entity.Property(row => row.PinnedPlanVersion).HasColumnName("pinned_plan_version").HasMaxLength(128);
            entity.Property(row => row.PinnedPlanChecksum).HasColumnName("pinned_plan_checksum").HasMaxLength(64);
            entity.Property(row => row.PinnedPlanStatus).HasColumnName("pinned_plan_status").HasMaxLength(32);
            entity.Property(row => row.PinnedTopologyDigest).HasColumnName("pinned_topology_digest").HasMaxLength(64);
            entity.Property(row => row.PinnedEffectiveFrom).HasColumnName("pinned_effective_from");
            entity.Property(row => row.PinnedExpiresAt).HasColumnName("pinned_expires_at");
            entity.Property(row => row.PinnedRoutingCode).HasColumnName("pinned_routing_code").HasMaxLength(128);
            entity.Property(row => row.LogicalDestination).HasColumnName("logical_destination").HasMaxLength(128);
            entity.Property(row => row.ExpectedPort).HasColumnName("expected_port");
            entity.Property(row => row.ObservedPort).HasColumnName("observed_port");
            entity.Property(row => row.IsExceptionRoute).HasColumnName("is_exception_route");
            entity.Property(row => row.ActiveRestriction).HasColumnName("active_restriction");
            entity.Property(row => row.ControllerSlotOccupied).HasColumnName("controller_slot_occupied");
            entity.Property(row => row.PostalDeviceEpoch).HasColumnName("postal_device_epoch");
            entity.Property(row => row.LastPostalSourceSequence).HasColumnName("last_postal_source_sequence");
            entity.Property(row => row.AggregateRevision).HasColumnName("aggregate_revision");
            entity.Property(row => row.SourceLineRevision).HasColumnName("source_line_revision");
            entity.Property(row => row.CreatedAt).HasColumnName("created_at");
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at");
            entity.Property(row => row.Xmin).HasColumnName("xmin").IsRowVersion();
            entity.HasIndex(row => new { row.HandlingCaseId, row.TransitId }).IsUnique();
            entity.HasIndex(row => row.RouteIntentId).IsUnique();
            entity.HasIndex(row => row.LineId).IsUnique().HasFilter("controller_slot_occupied");
        });

        modelBuilder.Entity<PostalRecognitionHistoryEntity>(entity =>
        {
            entity.ToTable("postal_recognition_history");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.PostalSortCaseId).HasColumnName("postal_sort_case_id");
            entity.Property(row => row.ObservationId).HasColumnName("observation_id");
            entity.Property(row => row.Outcome).HasColumnName("outcome").HasMaxLength(32);
            entity.Property(row => row.ExceptionReason).HasColumnName("exception_reason").HasMaxLength(64);
            entity.Property(row => row.PostalDeviceEpoch).HasColumnName("postal_device_epoch");
            entity.Property(row => row.SourceSequence).HasColumnName("source_sequence");
            entity.Property(row => row.SourceTime).HasColumnName("source_time");
            entity.Property(row => row.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb");
            entity.HasIndex(row => row.ObservationId).IsUnique();
            entity.HasIndex(row => new { row.PostalSortCaseId, row.PostalDeviceEpoch, row.SourceSequence }).IsUnique();
            entity.HasOne<PostalSortCaseEntity>().WithMany().HasForeignKey(row => row.PostalSortCaseId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PostalControlEpisodeEntity>(entity =>
        {
            entity.ToTable("postal_control_episodes");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.PostalSortCaseId).HasColumnName("postal_sort_case_id");
            entity.Property(row => row.Episode).HasColumnName("episode");
            entity.Property(row => row.Kind).HasColumnName("kind").HasMaxLength(64);
            entity.Property(row => row.Reason).HasColumnName("reason").HasMaxLength(256);
            entity.Property(row => row.RetrievalRequired).HasColumnName("retrieval_required");
            entity.Property(row => row.OpenedAt).HasColumnName("opened_at");
            entity.HasIndex(row => new { row.PostalSortCaseId, row.Episode }).IsUnique();
            entity.HasOne<PostalSortCaseEntity>().WithMany().HasForeignKey(row => row.PostalSortCaseId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PostalOperationEntity>(entity =>
        {
            entity.ToTable("postal_operations");
            entity.HasKey(row => row.OperationId);
            entity.Property(row => row.OperationId).HasColumnName("operation_id").HasMaxLength(128);
            entity.Property(row => row.PostalSortCaseId).HasColumnName("postal_sort_case_id");
            entity.Property(row => row.RouteIntentId).HasColumnName("route_intent_id");
            entity.Property(row => row.OperationKind).HasColumnName("operation_kind").HasMaxLength(32);
            entity.Property(row => row.PayloadHash).HasColumnName("payload_hash").HasMaxLength(64);
            entity.Property(row => row.OwnerEpoch).HasColumnName("owner_epoch");
            entity.Property(row => row.PostalDeviceEpoch).HasColumnName("postal_device_epoch");
            entity.Property(row => row.Status).HasColumnName("status").HasMaxLength(32);
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at");
            entity.HasIndex(row => new { row.OperationId, row.PayloadHash, row.OwnerEpoch }).IsUnique();
            entity.HasOne<PostalSortCaseEntity>().WithMany().HasForeignKey(row => row.PostalSortCaseId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PostalOperationEventEntity>(entity =>
        {
            entity.ToTable("postal_operation_events");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.OperationId).HasColumnName("operation_id").HasMaxLength(128);
            entity.Property(row => row.Status).HasColumnName("status").HasMaxLength(32);
            entity.Property(row => row.Detail).HasColumnName("detail").HasMaxLength(256);
            entity.Property(row => row.PostalDeviceEpoch).HasColumnName("postal_device_epoch");
            entity.Property(row => row.SourceSequence).HasColumnName("source_sequence");
            entity.Property(row => row.OccurredAt).HasColumnName("occurred_at");
            entity.HasIndex(row => new { row.OperationId, row.PostalDeviceEpoch, row.SourceSequence }).IsUnique();
            entity.HasOne<PostalOperationEntity>().WithMany().HasForeignKey(row => row.OperationId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PostalCausalInboxEntity>(entity =>
        {
            entity.ToTable("postal_causal_inbox");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.MessageId).HasColumnName("message_id").HasMaxLength(128);
            entity.Property(row => row.CanonicalHash).HasColumnName("canonical_hash").HasMaxLength(64);
            entity.Property(row => row.MessageKind).HasColumnName("message_kind").HasMaxLength(64);
            entity.Property(row => row.SourceAggregateRevision).HasColumnName("source_aggregate_revision");
            entity.Property(row => row.PostalSortCaseId).HasColumnName("postal_sort_case_id");
            entity.Property(row => row.RouteIntentId).HasColumnName("route_intent_id");
            entity.Property(row => row.CausalPredecessorRevision).HasColumnName("causal_predecessor_revision");
            entity.Property(row => row.ResultJson).HasColumnName("result_json").HasColumnType("jsonb");
            entity.Property(row => row.ReceivedAt).HasColumnName("received_at");
            entity.HasIndex(row => row.MessageId).IsUnique();
            entity.HasOne<PostalSortCaseEntity>().WithMany().HasForeignKey(row => row.PostalSortCaseId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PostalCausalOutboxEntity>(entity =>
        {
            entity.ToTable("postal_causal_outbox");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.MessageId).HasColumnName("message_id").HasMaxLength(128);
            entity.Property(row => row.CanonicalHash).HasColumnName("canonical_hash").HasMaxLength(64);
            entity.Property(row => row.MessageKind).HasColumnName("message_kind").HasMaxLength(64);
            entity.Property(row => row.PostalSortCaseId).HasColumnName("postal_sort_case_id");
            entity.Property(row => row.RouteIntentId).HasColumnName("route_intent_id");
            entity.Property(row => row.SourceAggregateRevision).HasColumnName("source_aggregate_revision");
            entity.Property(row => row.CausalPredecessorRevision).HasColumnName("causal_predecessor_revision");
            entity.Property(row => row.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb");
            entity.Property(row => row.CreatedAt).HasColumnName("created_at");
            entity.Property(row => row.DispatchedAt).HasColumnName("dispatched_at");
            entity.HasIndex(row => row.MessageId).IsUnique();
            entity.HasOne<PostalSortCaseEntity>().WithMany().HasForeignKey(row => row.PostalSortCaseId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PostalPhysicalEffectEntity>(entity =>
        {
            entity.ToTable("postal_physical_effects");
            entity.HasKey(row => row.EffectId);
            entity.Property(row => row.EffectId).HasColumnName("effect_id");
            entity.Property(row => row.LineId).HasColumnName("line_id").HasMaxLength(128);
            entity.Property(row => row.PostalSortCaseId).HasColumnName("postal_sort_case_id");
            entity.Property(row => row.RouteIntentId).HasColumnName("route_intent_id");
            entity.Property(row => row.HandlingCaseId).HasColumnName("handling_case_id");
            entity.Property(row => row.TransitId).HasColumnName("transit_id").HasMaxLength(128);
            entity.Property(row => row.CaseRevision).HasColumnName("case_revision");
            entity.Property(row => row.OwnerEpoch).HasColumnName("owner_epoch");
            entity.Property(row => row.CommandSequence).HasColumnName("command_sequence");
            entity.Property(row => row.EffectHash).HasColumnName("effect_hash").HasMaxLength(256);
            entity.Property(row => row.PayloadHash).HasColumnName("payload_hash").HasMaxLength(64);
            entity.Property(row => row.ContractProfileId).HasColumnName("contract_profile_id").HasMaxLength(128);
            entity.Property(row => row.ContractProfileVersion).HasColumnName("contract_profile_version");
            entity.Property(row => row.ContractProfileDigest).HasColumnName("contract_profile_digest").HasMaxLength(64);
            entity.Property(row => row.ExpectedSnapshotRevision).HasColumnName("expected_snapshot_revision");
            entity.Property(row => row.ExpectedPort).HasColumnName("expected_port");
            entity.Property(row => row.IsExceptionRoute).HasColumnName("is_exception_route");
            entity.Property(row => row.Status).HasColumnName("status").HasMaxLength(32);
            entity.Property(row => row.ClaimedAt).HasColumnName("claimed_at");
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at");
            entity.HasIndex(row => new { row.LineId, row.OwnerEpoch, row.CommandSequence }).IsUnique();
            entity.HasOne<PostalSortCaseEntity>().WithMany().HasForeignKey(row => row.PostalSortCaseId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PostalEventHistoryEntity>(entity =>
        {
            entity.ToTable("postal_event_history");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.PostalSortCaseId).HasColumnName("postal_sort_case_id");
            entity.Property(row => row.AggregateRevision).HasColumnName("aggregate_revision");
            entity.Property(row => row.Kind).HasColumnName("kind").HasMaxLength(128);
            entity.Property(row => row.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb");
            entity.Property(row => row.OccurredAt).HasColumnName("occurred_at");
            entity.HasIndex(row => new { row.PostalSortCaseId, row.AggregateRevision, row.Id });
            entity.HasOne<PostalSortCaseEntity>().WithMany().HasForeignKey(row => row.PostalSortCaseId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
