using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace CenterRuntime.Postgres.Migrations;

/// <inheritdoc />
public partial class _20260812132618_Slice5PostalSorting : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "contract_profile_digest",
            table: "pending_effects",
            type: "character varying(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "713f95d6dd6aa32d6c4ade026906ea61f9d47473812d0641663d840b55bd2da0");

        migrationBuilder.AddColumn<string>(
            name: "contract_profile_id",
            table: "pending_effects",
            type: "character varying(128)",
            maxLength: 128,
            nullable: false,
            defaultValue: "synthetic-integrated-line-v2");

        migrationBuilder.AddColumn<int>(
            name: "contract_profile_version",
            table: "pending_effects",
            type: "integer",
            nullable: false,
            defaultValue: 2);

        migrationBuilder.Sql("""
            UPDATE pending_effects
            SET status = 'ReconciliationRequired'
            WHERE status <> 'Confirmed';
            """);

        migrationBuilder.CreateTable(
            name: "center_profiles",
            columns: table => new
            {
                center_profile_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                topology_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                exception_port = table.Column<int>(type: "integer", nullable: false),
                reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_center_profiles", x => x.center_profile_id);
                table.UniqueConstraint("AK_center_profiles_center_profile_id_topology_digest", x => new { x.center_profile_id, x.topology_digest });
            });

        migrationBuilder.CreateTable(
            name: "postal_sort_cases",
            columns: table => new
            {
                postal_sort_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                line_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                handling_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                transit_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                postal_identifier_scheme = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                postal_identifier_value = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                route_intent_id = table.Column<Guid>(type: "uuid", nullable: false),
                recognition_outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                exception_reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                route_progress = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                physical_outcome = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                pinned_center_profile_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                pinned_plan_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                pinned_plan_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                pinned_plan_checksum = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                pinned_plan_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                pinned_topology_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                pinned_effective_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                pinned_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                pinned_routing_code = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                logical_destination = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                expected_port = table.Column<int>(type: "integer", nullable: true),
                observed_port = table.Column<int>(type: "integer", nullable: true),
                is_exception_route = table.Column<bool>(type: "boolean", nullable: false),
                active_restriction = table.Column<bool>(type: "boolean", nullable: false),
                controller_slot_occupied = table.Column<bool>(type: "boolean", nullable: false),
                postal_device_epoch = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                last_postal_source_sequence = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                aggregate_revision = table.Column<long>(type: "bigint", nullable: false),
                source_line_revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_postal_sort_cases", x => x.postal_sort_case_id);
            });

        migrationBuilder.CreateTable(
            name: "center_profile_ports",
            columns: table => new
            {
                center_profile_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                topology_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                physical_port = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_center_profile_ports", x => new { x.center_profile_id, x.topology_digest, x.physical_port });
                table.ForeignKey(
                    name: "FK_center_profile_ports_center_profiles_center_profile_id_topo~",
                    columns: x => new { x.center_profile_id, x.topology_digest },
                    principalTable: "center_profiles",
                    principalColumns: new[] { "center_profile_id", "topology_digest" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "sort_plans",
            columns: table => new
            {
                center_profile_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                plan_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                plan_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                topology_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                checksum = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                schema_version = table.Column<int>(type: "integer", nullable: false),
                effective_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                imported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sort_plans", x => new { x.center_profile_id, x.plan_id, x.plan_version });
                table.ForeignKey(
                    name: "FK_sort_plans_center_profiles_center_profile_id_topology_digest",
                    columns: x => new { x.center_profile_id, x.topology_digest },
                    principalTable: "center_profiles",
                    principalColumns: new[] { "center_profile_id", "topology_digest" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "postal_causal_inbox",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                message_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                canonical_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                message_kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                source_aggregate_revision = table.Column<long>(type: "bigint", nullable: false),
                postal_sort_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                route_intent_id = table.Column<Guid>(type: "uuid", nullable: false),
                causal_predecessor_revision = table.Column<long>(type: "bigint", nullable: false),
                result_json = table.Column<string>(type: "jsonb", nullable: false),
                received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_postal_causal_inbox", x => x.id);
                table.ForeignKey(
                    name: "FK_postal_causal_inbox_postal_sort_cases_postal_sort_case_id",
                    column: x => x.postal_sort_case_id,
                    principalTable: "postal_sort_cases",
                    principalColumn: "postal_sort_case_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "postal_causal_outbox",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                message_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                canonical_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                message_kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                postal_sort_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                route_intent_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_aggregate_revision = table.Column<long>(type: "bigint", nullable: false),
                causal_predecessor_revision = table.Column<long>(type: "bigint", nullable: false),
                payload_json = table.Column<string>(type: "jsonb", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                dispatched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_postal_causal_outbox", x => x.id);
                table.ForeignKey(
                    name: "FK_postal_causal_outbox_postal_sort_cases_postal_sort_case_id",
                    column: x => x.postal_sort_case_id,
                    principalTable: "postal_sort_cases",
                    principalColumn: "postal_sort_case_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "postal_control_episodes",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                postal_sort_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                episode = table.Column<int>(type: "integer", nullable: false),
                kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                reason = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                retrieval_required = table.Column<bool>(type: "boolean", nullable: false),
                opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_postal_control_episodes", x => x.id);
                table.ForeignKey(
                    name: "FK_postal_control_episodes_postal_sort_cases_postal_sort_case_~",
                    column: x => x.postal_sort_case_id,
                    principalTable: "postal_sort_cases",
                    principalColumn: "postal_sort_case_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "postal_event_history",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                postal_sort_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                aggregate_revision = table.Column<long>(type: "bigint", nullable: false),
                kind = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                payload_json = table.Column<string>(type: "jsonb", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_postal_event_history", x => x.id);
                table.ForeignKey(
                    name: "FK_postal_event_history_postal_sort_cases_postal_sort_case_id",
                    column: x => x.postal_sort_case_id,
                    principalTable: "postal_sort_cases",
                    principalColumn: "postal_sort_case_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "postal_operations",
            columns: table => new
            {
                operation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                postal_sort_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                route_intent_id = table.Column<Guid>(type: "uuid", nullable: false),
                operation_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                owner_epoch = table.Column<long>(type: "bigint", nullable: false),
                postal_device_epoch = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_postal_operations", x => x.operation_id);
                table.ForeignKey(
                    name: "FK_postal_operations_postal_sort_cases_postal_sort_case_id",
                    column: x => x.postal_sort_case_id,
                    principalTable: "postal_sort_cases",
                    principalColumn: "postal_sort_case_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "postal_physical_effects",
            columns: table => new
            {
                effect_id = table.Column<Guid>(type: "uuid", nullable: false),
                line_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                postal_sort_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                route_intent_id = table.Column<Guid>(type: "uuid", nullable: false),
                handling_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                transit_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                case_revision = table.Column<long>(type: "bigint", nullable: false),
                owner_epoch = table.Column<long>(type: "bigint", nullable: false),
                command_sequence = table.Column<long>(type: "bigint", nullable: false),
                effect_hash = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                contract_profile_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                contract_profile_version = table.Column<int>(type: "integer", nullable: false),
                contract_profile_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                expected_snapshot_revision = table.Column<long>(type: "bigint", nullable: false),
                expected_port = table.Column<int>(type: "integer", nullable: false),
                is_exception_route = table.Column<bool>(type: "boolean", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                claimed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_postal_physical_effects", x => x.effect_id);
                table.ForeignKey(
                    name: "FK_postal_physical_effects_postal_sort_cases_postal_sort_case_~",
                    column: x => x.postal_sort_case_id,
                    principalTable: "postal_sort_cases",
                    principalColumn: "postal_sort_case_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "postal_recognition_history",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                postal_sort_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                observation_id = table.Column<Guid>(type: "uuid", nullable: false),
                outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                exception_reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                postal_device_epoch = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                source_sequence = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                source_time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                payload_json = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_postal_recognition_history", x => x.id);
                table.ForeignKey(
                    name: "FK_postal_recognition_history_postal_sort_cases_postal_sort_ca~",
                    column: x => x.postal_sort_case_id,
                    principalTable: "postal_sort_cases",
                    principalColumn: "postal_sort_case_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "sort_plan_entries",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                center_profile_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                topology_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                plan_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                plan_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                routing_code = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                logical_destination = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                physical_port = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sort_plan_entries", x => x.id);
                table.ForeignKey(
                    name: "FK_sort_plan_entries_center_profile_ports_center_profile_id_to~",
                    columns: x => new { x.center_profile_id, x.topology_digest, x.physical_port },
                    principalTable: "center_profile_ports",
                    principalColumns: new[] { "center_profile_id", "topology_digest", "physical_port" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_sort_plan_entries_sort_plans_center_profile_id_plan_id_plan~",
                    columns: x => new { x.center_profile_id, x.plan_id, x.plan_version },
                    principalTable: "sort_plans",
                    principalColumns: new[] { "center_profile_id", "plan_id", "plan_version" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "sort_plan_status_events",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                center_profile_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                plan_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                plan_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                checksum = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                reason = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sort_plan_status_events", x => x.id);
                table.ForeignKey(
                    name: "FK_sort_plan_status_events_sort_plans_center_profile_id_plan_i~",
                    columns: x => new { x.center_profile_id, x.plan_id, x.plan_version },
                    principalTable: "sort_plans",
                    principalColumns: new[] { "center_profile_id", "plan_id", "plan_version" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "postal_operation_events",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                operation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                detail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                postal_device_epoch = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                source_sequence = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_postal_operation_events", x => x.id);
                table.ForeignKey(
                    name: "FK_postal_operation_events_postal_operations_operation_id",
                    column: x => x.operation_id,
                    principalTable: "postal_operations",
                    principalColumn: "operation_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_postal_causal_inbox_message_id",
            table: "postal_causal_inbox",
            column: "message_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_postal_causal_inbox_postal_sort_case_id",
            table: "postal_causal_inbox",
            column: "postal_sort_case_id");

        migrationBuilder.CreateIndex(
            name: "IX_postal_causal_outbox_message_id",
            table: "postal_causal_outbox",
            column: "message_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_postal_causal_outbox_postal_sort_case_id",
            table: "postal_causal_outbox",
            column: "postal_sort_case_id");

        migrationBuilder.CreateIndex(
            name: "IX_postal_control_episodes_postal_sort_case_id_episode",
            table: "postal_control_episodes",
            columns: new[] { "postal_sort_case_id", "episode" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_postal_event_history_postal_sort_case_id_aggregate_revision~",
            table: "postal_event_history",
            columns: new[] { "postal_sort_case_id", "aggregate_revision", "id" });

        migrationBuilder.CreateIndex(
            name: "IX_postal_operation_events_operation_id_postal_device_epoch_so~",
            table: "postal_operation_events",
            columns: new[] { "operation_id", "postal_device_epoch", "source_sequence" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_postal_operations_operation_id_payload_hash_owner_epoch",
            table: "postal_operations",
            columns: new[] { "operation_id", "payload_hash", "owner_epoch" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_postal_operations_postal_sort_case_id",
            table: "postal_operations",
            column: "postal_sort_case_id");

        migrationBuilder.CreateIndex(
            name: "IX_postal_physical_effects_line_id_owner_epoch_command_sequence",
            table: "postal_physical_effects",
            columns: new[] { "line_id", "owner_epoch", "command_sequence" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_postal_physical_effects_postal_sort_case_id",
            table: "postal_physical_effects",
            column: "postal_sort_case_id");

        migrationBuilder.CreateIndex(
            name: "IX_postal_recognition_history_observation_id",
            table: "postal_recognition_history",
            column: "observation_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_postal_recognition_history_postal_sort_case_id_postal_devic~",
            table: "postal_recognition_history",
            columns: new[] { "postal_sort_case_id", "postal_device_epoch", "source_sequence" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_postal_sort_cases_handling_case_id_transit_id",
            table: "postal_sort_cases",
            columns: new[] { "handling_case_id", "transit_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_postal_sort_cases_line_id",
            table: "postal_sort_cases",
            column: "line_id",
            unique: true,
            filter: "controller_slot_occupied");

        migrationBuilder.CreateIndex(
            name: "IX_postal_sort_cases_route_intent_id",
            table: "postal_sort_cases",
            column: "route_intent_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_sort_plan_entries_center_profile_id_plan_id_plan_version_ro~",
            table: "sort_plan_entries",
            columns: new[] { "center_profile_id", "plan_id", "plan_version", "routing_code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_sort_plan_entries_center_profile_id_topology_digest_physica~",
            table: "sort_plan_entries",
            columns: new[] { "center_profile_id", "topology_digest", "physical_port" });

        migrationBuilder.CreateIndex(
            name: "IX_sort_plan_status_events_center_profile_id_plan_id_plan_vers~",
            table: "sort_plan_status_events",
            columns: new[] { "center_profile_id", "plan_id", "plan_version", "id" });

        migrationBuilder.CreateIndex(
            name: "IX_sort_plans_center_profile_id_topology_digest",
            table: "sort_plans",
            columns: new[] { "center_profile_id", "topology_digest" });

        migrationBuilder.CreateIndex(
            name: "IX_sort_plans_checksum",
            table: "sort_plans",
            column: "checksum");

        migrationBuilder.Sql("""
            CREATE EXTENSION IF NOT EXISTS btree_gist;

            ALTER TABLE sort_plans
                ADD CONSTRAINT sort_plans_interval_nonempty
                CHECK (effective_from < expires_at);

            ALTER TABLE sort_plans
                ADD CONSTRAINT sort_plans_center_scope_no_overlap
                EXCLUDE USING gist (
                    center_profile_id WITH =,
                    tstzrange(effective_from, expires_at, '[)') WITH &&
                );

            CREATE FUNCTION reject_slice5_append_only_mutation()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $function$
            BEGIN
                RAISE EXCEPTION '% is append-only', TG_TABLE_NAME USING ERRCODE = '55000';
            END;
            $function$;

            CREATE TRIGGER sort_plans_append_only
                BEFORE UPDATE OR DELETE ON sort_plans
                FOR EACH ROW EXECUTE FUNCTION reject_slice5_append_only_mutation();
            CREATE TRIGGER sort_plan_entries_append_only
                BEFORE UPDATE OR DELETE ON sort_plan_entries
                FOR EACH ROW EXECUTE FUNCTION reject_slice5_append_only_mutation();
            CREATE TRIGGER sort_plan_status_events_append_only
                BEFORE UPDATE OR DELETE ON sort_plan_status_events
                FOR EACH ROW EXECUTE FUNCTION reject_slice5_append_only_mutation();
            CREATE TRIGGER postal_recognition_history_append_only
                BEFORE UPDATE OR DELETE ON postal_recognition_history
                FOR EACH ROW EXECUTE FUNCTION reject_slice5_append_only_mutation();
            CREATE TRIGGER postal_control_episodes_append_only
                BEFORE UPDATE OR DELETE ON postal_control_episodes
                FOR EACH ROW EXECUTE FUNCTION reject_slice5_append_only_mutation();
            CREATE TRIGGER postal_operation_events_append_only
                BEFORE UPDATE OR DELETE ON postal_operation_events
                FOR EACH ROW EXECUTE FUNCTION reject_slice5_append_only_mutation();
            CREATE TRIGGER postal_causal_inbox_append_only
                BEFORE UPDATE OR DELETE ON postal_causal_inbox
                FOR EACH ROW EXECUTE FUNCTION reject_slice5_append_only_mutation();
            CREATE TRIGGER postal_event_history_append_only
                BEFORE UPDATE OR DELETE ON postal_event_history
                FOR EACH ROW EXECUTE FUNCTION reject_slice5_append_only_mutation();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP FUNCTION IF EXISTS reject_slice5_append_only_mutation() CASCADE;");

        migrationBuilder.DropTable(
            name: "postal_causal_inbox");

        migrationBuilder.DropTable(
            name: "postal_causal_outbox");

        migrationBuilder.DropTable(
            name: "postal_control_episodes");

        migrationBuilder.DropTable(
            name: "postal_event_history");

        migrationBuilder.DropTable(
            name: "postal_operation_events");

        migrationBuilder.DropTable(
            name: "postal_physical_effects");

        migrationBuilder.DropTable(
            name: "postal_recognition_history");

        migrationBuilder.DropTable(
            name: "sort_plan_entries");

        migrationBuilder.DropTable(
            name: "sort_plan_status_events");

        migrationBuilder.DropTable(
            name: "postal_operations");

        migrationBuilder.DropTable(
            name: "center_profile_ports");

        migrationBuilder.DropTable(
            name: "sort_plans");

        migrationBuilder.DropTable(
            name: "postal_sort_cases");

        migrationBuilder.DropTable(
            name: "center_profiles");

        migrationBuilder.DropColumn(
            name: "contract_profile_digest",
            table: "pending_effects");

        migrationBuilder.DropColumn(
            name: "contract_profile_id",
            table: "pending_effects");

        migrationBuilder.DropColumn(
            name: "contract_profile_version",
            table: "pending_effects");
    }
}
