using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261130094618_AddAssetsDeepP6 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateSequence(
            name: "doc_ent");

        migrationBuilder.CreateSequence(
            name: "doc_iba");

        migrationBuilder.CreateSequence(
            name: "doc_sec");

        migrationBuilder.CreateSequence(
            name: "doc_slc");

        migrationBuilder.CreateSequence(
            name: "doc_sof");

        migrationBuilder.CreateSequence(
            name: "doc_srt");

        migrationBuilder.CreateSequence(
            name: "doc_stc");

        migrationBuilder.CreateSequence(
            name: "doc_swo");

        migrationBuilder.CreateSequence(
            name: "doc_tap");

        migrationBuilder.CreateTable(
            name: "entitlement_results",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                account_id = table.Column<string>(type: "text", nullable: false),
                inputs_json = table.Column<string>(type: "text", nullable: false),
                coverage = table.Column<string>(type: "text", nullable: false),
                reason_code = table.Column<string>(type: "text", nullable: false),
                selected_contract_id = table.Column<string>(type: "text", nullable: true),
                selected_contract_version = table.Column<int>(type: "integer", nullable: true),
                matched_rule_ids_json = table.Column<string>(type: "text", nullable: false),
                excluded_from_covered_billing = table.Column<bool>(type: "boolean", nullable: false),
                determined_by = table.Column<string>(type: "text", nullable: false),
                determined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_entitlement_results", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "entitlement_rules",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                contract_id = table.Column<string>(type: "text", nullable: false),
                contract_version = table.Column<int>(type: "integer", nullable: false),
                account_id = table.Column<string>(type: "text", nullable: true),
                asset_tag = table.Column<string>(type: "text", nullable: true),
                offering_code = table.Column<string>(type: "text", nullable: true),
                geography = table.Column<string>(type: "text", nullable: true),
                precedence = table.Column<int>(type: "integer", nullable: false),
                effective_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                effective_to = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_entitlement_rules", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "installed_base_assets",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                account_id = table.Column<string>(type: "text", nullable: false),
                serial = table.Column<string>(type: "text", nullable: false),
                tag = table.Column<string>(type: "text", nullable: false),
                model = table.Column<string>(type: "text", nullable: false),
                location_id = table.Column<string>(type: "text", nullable: true),
                status = table.Column<string>(type: "text", nullable: false),
                serial_scope = table.Column<string>(type: "text", nullable: false),
                history_json = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_installed_base_assets", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "service_escalations",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                case_id = table.Column<string>(type: "text", nullable: false),
                step_id = table.Column<string>(type: "text", nullable: false),
                rule_version = table.Column<int>(type: "integer", nullable: false),
                threshold_hours = table.Column<decimal>(type: "numeric", nullable: false),
                fired = table.Column<bool>(type: "boolean", nullable: false),
                outcome = table.Column<string>(type: "text", nullable: false),
                fired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                fired_by = table.Column<string>(type: "text", nullable: true),
                notification_attempts = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_service_escalations", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "service_offerings",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                category = table.Column<string>(type: "text", nullable: false),
                channels = table.Column<string>(type: "text", nullable: false),
                default_priority = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                effective_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                effective_to = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_service_offerings", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "service_routes",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                case_id = table.Column<string>(type: "text", nullable: false),
                ruleset_id = table.Column<string>(type: "text", nullable: false),
                ruleset_json = table.Column<string>(type: "text", nullable: false),
                queue_id = table.Column<string>(type: "text", nullable: false),
                rule_id = table.Column<string>(type: "text", nullable: true),
                missing_dimension = table.Column<string>(type: "text", nullable: true),
                routed_by = table.Column<string>(type: "text", nullable: false),
                routed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                reassigned_to_queue = table.Column<string>(type: "text", nullable: true),
                reassigned_by = table.Column<string>(type: "text", nullable: true),
                reassigned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                reassign_reason = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_service_routes", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "service_taxonomy_codes",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<int>(type: "integer", nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                active = table.Column<bool>(type: "boolean", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_service_taxonomy_codes", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "sla_calendar_instances",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                case_id = table.Column<string>(type: "text", nullable: false),
                clock = table.Column<string>(type: "text", nullable: false),
                calendar_id = table.Column<string>(type: "text", nullable: false),
                target_rule_version = table.Column<int>(type: "integer", nullable: false),
                inputs_json = table.Column<string>(type: "text", nullable: false),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sla_calendar_instances", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "sla_calendars",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                time_zone = table.Column<string>(type: "text", nullable: false),
                intervals_json = table.Column<string>(type: "text", nullable: false),
                holidays_json = table.Column<string>(type: "text", nullable: false),
                targets_json = table.Column<string>(type: "text", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sla_calendars", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "sla_pauses",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                case_id = table.Column<string>(type: "text", nullable: false),
                clock = table.Column<string>(type: "text", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                resumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                paused_by = table.Column<string>(type: "text", nullable: false),
                resumed_by = table.Column<string>(type: "text", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sla_pauses", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "technician_appointments",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                work_order_id = table.Column<string>(type: "text", nullable: false),
                technician_id = table.Column<string>(type: "text", nullable: false),
                required_skills_json = table.Column<string>(type: "text", nullable: false),
                window_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                window_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                previous_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                previous_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_technician_appointments", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "technician_profiles",
            columns: table => new
            {
                technician_id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                skills = table.Column<string>(type: "text", nullable: false),
                max_concurrent = table.Column<int>(type: "integer", nullable: false),
                unavailability_json = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_technician_profiles", x => new { x.technician_id, x.tenant_id, x.legal_entity_id });
            });

        migrationBuilder.CreateTable(
            name: "work_orders",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                case_id = table.Column<string>(type: "text", nullable: false),
                source_link = table.Column<string>(type: "text", nullable: false),
                title = table.Column<string>(type: "text", nullable: false),
                requested_work = table.Column<string>(type: "text", nullable: true),
                location_id = table.Column<string>(type: "text", nullable: true),
                requires_labor = table.Column<bool>(type: "boolean", nullable: false),
                requires_parts = table.Column<bool>(type: "boolean", nullable: false),
                requires_inspection = table.Column<bool>(type: "boolean", nullable: false),
                requires_evidence = table.Column<bool>(type: "boolean", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                diagnosis_code = table.Column<string>(type: "text", nullable: true),
                completed_by = table.Column<string>(type: "text", nullable: true),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                completion_json = table.Column<string>(type: "text", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_work_orders", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_entitlement_results_tenant_id_legal_entity_id",
            table: "entitlement_results",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_entitlement_results_tenant_id_legal_entity_id_account_id",
            table: "entitlement_results",
            columns: new[] { "tenant_id", "legal_entity_id", "account_id" });

        migrationBuilder.CreateIndex(
            name: "IX_entitlement_rules_effective_from",
            table: "entitlement_rules",
            column: "effective_from");

        migrationBuilder.CreateIndex(
            name: "IX_entitlement_rules_tenant_id_legal_entity_id",
            table: "entitlement_rules",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_entitlement_rules_tenant_id_legal_entity_id_account_id",
            table: "entitlement_rules",
            columns: new[] { "tenant_id", "legal_entity_id", "account_id" });

        migrationBuilder.CreateIndex(
            name: "IX_installed_base_assets_account_id",
            table: "installed_base_assets",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "IX_installed_base_assets_tenant_id_legal_entity_id",
            table: "installed_base_assets",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_installed_base_assets_tenant_id_legal_entity_id_serial",
            table: "installed_base_assets",
            columns: new[] { "tenant_id", "legal_entity_id", "serial" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_service_escalations_tenant_id_legal_entity_id_case_id_step_~",
            table: "service_escalations",
            columns: new[] { "tenant_id", "legal_entity_id", "case_id", "step_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_service_offerings_tenant_id_legal_entity_id",
            table: "service_offerings",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_service_offerings_tenant_id_legal_entity_id_code_version",
            table: "service_offerings",
            columns: new[] { "tenant_id", "legal_entity_id", "code", "version" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_service_routes_tenant_id_legal_entity_id",
            table: "service_routes",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_service_routes_tenant_id_legal_entity_id_case_id",
            table: "service_routes",
            columns: new[] { "tenant_id", "legal_entity_id", "case_id" });

        migrationBuilder.CreateIndex(
            name: "IX_service_taxonomy_codes_tenant_id_legal_entity_id_code_kind",
            table: "service_taxonomy_codes",
            columns: new[] { "tenant_id", "legal_entity_id", "code", "kind" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_sla_calendar_instances_calendar_id",
            table: "sla_calendar_instances",
            column: "calendar_id");

        migrationBuilder.CreateIndex(
            name: "IX_sla_calendar_instances_tenant_id_legal_entity_id",
            table: "sla_calendar_instances",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_sla_calendar_instances_tenant_id_legal_entity_id_case_id_cl~",
            table: "sla_calendar_instances",
            columns: new[] { "tenant_id", "legal_entity_id", "case_id", "clock" });

        migrationBuilder.CreateIndex(
            name: "IX_sla_calendars_tenant_id_legal_entity_id",
            table: "sla_calendars",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_sla_pauses_tenant_id_legal_entity_id_case_id_clock",
            table: "sla_pauses",
            columns: new[] { "tenant_id", "legal_entity_id", "case_id", "clock" });

        migrationBuilder.CreateIndex(
            name: "IX_technician_appointments_technician_id",
            table: "technician_appointments",
            column: "technician_id");

        migrationBuilder.CreateIndex(
            name: "IX_technician_appointments_tenant_id_legal_entity_id",
            table: "technician_appointments",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_technician_appointments_work_order_id",
            table: "technician_appointments",
            column: "work_order_id");

        migrationBuilder.CreateIndex(
            name: "IX_work_orders_case_id",
            table: "work_orders",
            column: "case_id");

        migrationBuilder.CreateIndex(
            name: "IX_work_orders_tenant_id_legal_entity_id",
            table: "work_orders",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_work_orders_tenant_id_legal_entity_id_case_id_source_link",
            table: "work_orders",
            columns: new[] { "tenant_id", "legal_entity_id", "case_id", "source_link" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "entitlement_results");

        migrationBuilder.DropTable(
            name: "entitlement_rules");

        migrationBuilder.DropTable(
            name: "installed_base_assets");

        migrationBuilder.DropTable(
            name: "service_escalations");

        migrationBuilder.DropTable(
            name: "service_offerings");

        migrationBuilder.DropTable(
            name: "service_routes");

        migrationBuilder.DropTable(
            name: "service_taxonomy_codes");

        migrationBuilder.DropTable(
            name: "sla_calendar_instances");

        migrationBuilder.DropTable(
            name: "sla_calendars");

        migrationBuilder.DropTable(
            name: "sla_pauses");

        migrationBuilder.DropTable(
            name: "technician_appointments");

        migrationBuilder.DropTable(
            name: "technician_profiles");

        migrationBuilder.DropTable(
            name: "work_orders");

        migrationBuilder.DropSequence(
            name: "doc_ent");

        migrationBuilder.DropSequence(
            name: "doc_iba");

        migrationBuilder.DropSequence(
            name: "doc_sec");

        migrationBuilder.DropSequence(
            name: "doc_slc");

        migrationBuilder.DropSequence(
            name: "doc_sof");

        migrationBuilder.DropSequence(
            name: "doc_srt");

        migrationBuilder.DropSequence(
            name: "doc_stc");

        migrationBuilder.DropSequence(
            name: "doc_swo");

        migrationBuilder.DropSequence(
            name: "doc_tap");
    }
}
