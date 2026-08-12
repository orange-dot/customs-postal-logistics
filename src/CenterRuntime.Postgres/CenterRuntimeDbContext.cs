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
    }
}
