using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace CenterRuntime.Postgres.Migrations;

/// <inheritdoc />
public partial class _20260811210224_InitialSlice4 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "customs_requirements",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                handling_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                requirement_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                evidence_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                episode = table.Column<int>(type: "integer", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_customs_requirements", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "customs_statements",
            columns: table => new
            {
                statement_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                handling_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_sequence = table.Column<long>(type: "bigint", nullable: false),
                source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                requirement_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                evidence_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                episode = table.Column<int>(type: "integer", nullable: false),
                supersedes_statement_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_customs_statements", x => x.statement_id);
            });

        migrationBuilder.CreateTable(
            name: "integration_inbox",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                source_identity = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                contract_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                message_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                payload_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                result_json = table.Column<string>(type: "jsonb", nullable: false),
                received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_integration_inbox", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "line_aggregates",
            columns: table => new
            {
                line_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                aggregate_revision = table.Column<long>(type: "bigint", nullable: false),
                line_owner_epoch = table.Column<long>(type: "bigint", nullable: false),
                snapshot_json = table.Column<string>(type: "jsonb", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_line_aggregates", x => x.line_id);
            });

        migrationBuilder.CreateTable(
            name: "line_owners",
            columns: table => new
            {
                line_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                owner_epoch = table.Column<long>(type: "bigint", nullable: false),
                owner_instance_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                heartbeat_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_line_owners", x => x.line_id);
            });

        migrationBuilder.CreateTable(
            name: "manual_resolutions",
            columns: table => new
            {
                resolution_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                handling_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                scope_json = table.Column<string>(type: "jsonb", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_manual_resolutions", x => x.resolution_id);
            });

        migrationBuilder.CreateTable(
            name: "pending_effects",
            columns: table => new
            {
                effect_id = table.Column<Guid>(type: "uuid", nullable: false),
                line_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                owner_epoch = table.Column<long>(type: "bigint", nullable: false),
                command_sequence = table.Column<long>(type: "bigint", nullable: false),
                payload_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                command_kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                transit_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                expected_snapshot_revision = table.Column<long>(type: "bigint", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                is_physical = table.Column<bool>(type: "boolean", nullable: false),
                claimed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_pending_effects", x => x.effect_id);
            });

        migrationBuilder.CreateTable(
            name: "registration_snapshots",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                line_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                source_revision = table.Column<long>(type: "bigint", nullable: false),
                snapshot_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                payload_json = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_registration_snapshots", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "runtime_events",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                line_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                aggregate_revision = table.Column<long>(type: "bigint", nullable: false),
                kind = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                payload = table.Column<string>(type: "jsonb", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_runtime_events", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "xray_operations",
            columns: table => new
            {
                operation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                line_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                transit_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                payload_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                device_epoch = table.Column<long>(type: "bigint", nullable: false),
                line_owner_epoch = table.Column<long>(type: "bigint", nullable: false),
                operation_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_xray_operations", x => x.operation_id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_customs_requirements_handling_case_id_requirement_id_eviden~",
            table: "customs_requirements",
            columns: new[] { "handling_case_id", "requirement_id", "evidence_version", "episode" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_customs_statements_handling_case_id_episode",
            table: "customs_statements",
            columns: new[] { "handling_case_id", "episode" });

        migrationBuilder.CreateIndex(
            name: "IX_customs_statements_source_sequence",
            table: "customs_statements",
            column: "source_sequence",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_integration_inbox_source_identity_contract_version_message_~",
            table: "integration_inbox",
            columns: new[] { "source_identity", "contract_version", "message_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_pending_effects_line_id_owner_epoch_command_sequence",
            table: "pending_effects",
            columns: new[] { "line_id", "owner_epoch", "command_sequence" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_registration_snapshots_line_id_source_revision",
            table: "registration_snapshots",
            columns: new[] { "line_id", "source_revision" });

        migrationBuilder.CreateIndex(
            name: "IX_runtime_events_line_id_aggregate_revision",
            table: "runtime_events",
            columns: new[] { "line_id", "aggregate_revision" });

        migrationBuilder.CreateIndex(
            name: "IX_xray_operations_line_id_transit_id",
            table: "xray_operations",
            columns: new[] { "line_id", "transit_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "customs_requirements");

        migrationBuilder.DropTable(
            name: "customs_statements");

        migrationBuilder.DropTable(
            name: "integration_inbox");

        migrationBuilder.DropTable(
            name: "line_aggregates");

        migrationBuilder.DropTable(
            name: "line_owners");

        migrationBuilder.DropTable(
            name: "manual_resolutions");

        migrationBuilder.DropTable(
            name: "pending_effects");

        migrationBuilder.DropTable(
            name: "registration_snapshots");

        migrationBuilder.DropTable(
            name: "runtime_events");

        migrationBuilder.DropTable(
            name: "xray_operations");
    }
}
