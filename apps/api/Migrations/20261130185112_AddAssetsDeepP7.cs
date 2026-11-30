using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261130185112_AddAssetsDeepP7 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateSequence(
            name: "doc_fsb");

        migrationBuilder.CreateSequence(
            name: "doc_pmg");

        migrationBuilder.CreateSequence(
            name: "doc_pmp");

        migrationBuilder.CreateSequence(
            name: "doc_scno");

        migrationBuilder.CreateSequence(
            name: "doc_snl");

        migrationBuilder.CreateSequence(
            name: "doc_wae");

        migrationBuilder.CreateSequence(
            name: "doc_wcc");

        migrationBuilder.CreateSequence(
            name: "doc_wel");

        migrationBuilder.CreateSequence(
            name: "doc_wll");

        migrationBuilder.CreateSequence(
            name: "doc_wpt");

        migrationBuilder.CreateTable(
            name: "field_sync_batches",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                device_id = table.Column<string>(type: "text", nullable: false),
                actor_id = table.Column<string>(type: "text", nullable: false),
                mutation_count = table.Column<int>(type: "integer", nullable: false),
                applied_count = table.Column<int>(type: "integer", nullable: false),
                duplicate_count = table.Column<int>(type: "integer", nullable: false),
                conflict_count = table.Column<int>(type: "integer", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_field_sync_batches", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "field_sync_conflicts",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                batch_id = table.Column<string>(type: "text", nullable: false),
                client_mutation_id = table.Column<string>(type: "text", nullable: false),
                entity_type = table.Column<string>(type: "text", nullable: false),
                entity_id = table.Column<string>(type: "text", nullable: false),
                client_payload_json = table.Column<string>(type: "text", nullable: false),
                server_version_json = table.Column<string>(type: "text", nullable: false),
                applied = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_field_sync_conflicts", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "pm_generations",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                plan_id = table.Column<string>(type: "text", nullable: false),
                plan_version = table.Column<int>(type: "integer", nullable: false),
                cycle = table.Column<int>(type: "integer", nullable: false),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                flag_reason = table.Column<string>(type: "text", nullable: true),
                work_order_id = table.Column<string>(type: "text", nullable: true),
                maintenance_event_id = table.Column<string>(type: "text", nullable: true),
                meter_note = table.Column<string>(type: "text", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_pm_generations", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "pm_plans",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                installed_base_asset_id = table.Column<string>(type: "text", nullable: true),
                resource_code = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<int>(type: "integer", nullable: false),
                title = table.Column<string>(type: "text", nullable: false),
                interval_days = table.Column<int>(type: "integer", nullable: false),
                meter_threshold = table.Column<decimal>(type: "numeric", nullable: false),
                rollover_policy = table.Column<int>(type: "integer", nullable: false),
                estimated_hours = table.Column<int>(type: "integer", nullable: false),
                effective_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_pm_plans", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "service_case_notes",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                case_id = table.Column<string>(type: "text", nullable: false),
                body = table.Column<string>(type: "text", nullable: false),
                visibility = table.Column<int>(type: "integer", nullable: false),
                attachment_checksum = table.Column<string>(type: "text", nullable: true),
                visibility_changed_by = table.Column<string>(type: "text", nullable: true),
                visibility_changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_service_case_notes", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "service_notification_log",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                case_id = table.Column<string>(type: "text", nullable: false),
                recipient_id = table.Column<string>(type: "text", nullable: false),
                @event = table.Column<string>(name: "event", type: "text", nullable: false),
                template_id = table.Column<string>(type: "text", nullable: false),
                template_version = table.Column<int>(type: "integer", nullable: false),
                language = table.Column<string>(type: "text", nullable: false),
                channel = table.Column<string>(type: "text", nullable: false),
                mandatory = table.Column<bool>(type: "boolean", nullable: false),
                result = table.Column<string>(type: "text", nullable: false),
                fallback_used = table.Column<bool>(type: "boolean", nullable: false),
                correlation_id = table.Column<string>(type: "text", nullable: false),
                decision_reason = table.Column<string>(type: "text", nullable: true),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_service_notification_log", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "service_notification_preferences",
            columns: table => new
            {
                recipient_id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                language = table.Column<string>(type: "text", nullable: false),
                channels = table.Column<string>(type: "text", nullable: false),
                opted_out_events = table.Column<string>(type: "text", nullable: false),
                updated_by = table.Column<string>(type: "text", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_service_notification_preferences", x => new { x.recipient_id, x.tenant_id, x.legal_entity_id });
            });

        migrationBuilder.CreateTable(
            name: "wo_acceptance_evidence",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                work_order_id = table.Column<string>(type: "text", nullable: false),
                method = table.Column<int>(type: "integer", nullable: false),
                signer_name = table.Column<string>(type: "text", nullable: true),
                checksum = table.Column<string>(type: "text", nullable: true),
                reason_code = table.Column<string>(type: "text", nullable: true),
                server_time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_wo_acceptance_evidence", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "wo_charge_candidates",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                work_order_id = table.Column<string>(type: "text", nullable: false),
                source_entry_type = table.Column<string>(type: "text", nullable: false),
                source_entry_id = table.Column<string>(type: "text", nullable: false),
                classification = table.Column<int>(type: "integer", nullable: false),
                quantity = table.Column<decimal>(type: "numeric", nullable: false),
                unit_price = table.Column<decimal>(type: "numeric", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                charge_eligible = table.Column<bool>(type: "boolean", nullable: false),
                rate_rule_id = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_wo_charge_candidates", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "wo_expense_lines",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                work_order_id = table.Column<string>(type: "text", nullable: false),
                technician_id = table.Column<string>(type: "text", nullable: false),
                category = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                billable = table.Column<bool>(type: "boolean", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                charge_category = table.Column<string>(type: "text", nullable: true),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_wo_expense_lines", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "wo_labor_lines",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                work_order_id = table.Column<string>(type: "text", nullable: false),
                technician_id = table.Column<string>(type: "text", nullable: false),
                start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                exception_flag = table.Column<bool>(type: "boolean", nullable: false),
                exception_reason = table.Column<string>(type: "text", nullable: true),
                status = table.Column<int>(type: "integer", nullable: false),
                cost_category = table.Column<string>(type: "text", nullable: true),
                charge_category = table.Column<string>(type: "text", nullable: true),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_wo_labor_lines", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "wo_part_transactions",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                work_order_id = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<int>(type: "integer", nullable: false),
                item_sku = table.Column<string>(type: "text", nullable: false),
                location_id = table.Column<string>(type: "text", nullable: false),
                qty = table.Column<decimal>(type: "numeric", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                reservation_id = table.Column<string>(type: "text", nullable: true),
                movement_ref = table.Column<string>(type: "text", nullable: true),
                reserved_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                policy_note = table.Column<string>(type: "text", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_wo_part_transactions", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_field_sync_batches_device_id",
            table: "field_sync_batches",
            column: "device_id");

        migrationBuilder.CreateIndex(
            name: "IX_field_sync_batches_tenant_id_legal_entity_id",
            table: "field_sync_batches",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_field_sync_conflicts_tenant_id_legal_entity_id_client_mutat~",
            table: "field_sync_conflicts",
            columns: new[] { "tenant_id", "legal_entity_id", "client_mutation_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_field_sync_conflicts_tenant_id_legal_entity_id_entity_type_~",
            table: "field_sync_conflicts",
            columns: new[] { "tenant_id", "legal_entity_id", "entity_type", "entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_pm_generations_tenant_id_legal_entity_id_plan_id_cycle",
            table: "pm_generations",
            columns: new[] { "tenant_id", "legal_entity_id", "plan_id", "cycle" });

        migrationBuilder.CreateIndex(
            name: "IX_pm_generations_tenant_id_legal_entity_id_work_order_id",
            table: "pm_generations",
            columns: new[] { "tenant_id", "legal_entity_id", "work_order_id" });

        migrationBuilder.CreateIndex(
            name: "IX_pm_plans_tenant_id_legal_entity_id",
            table: "pm_plans",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_pm_plans_tenant_id_legal_entity_id_installed_base_asset_id",
            table: "pm_plans",
            columns: new[] { "tenant_id", "legal_entity_id", "installed_base_asset_id" });

        migrationBuilder.CreateIndex(
            name: "IX_service_case_notes_tenant_id_legal_entity_id",
            table: "service_case_notes",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_service_case_notes_tenant_id_legal_entity_id_case_id",
            table: "service_case_notes",
            columns: new[] { "tenant_id", "legal_entity_id", "case_id" });

        migrationBuilder.CreateIndex(
            name: "IX_service_notification_log_tenant_id_legal_entity_id",
            table: "service_notification_log",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_service_notification_log_tenant_id_legal_entity_id_case_id",
            table: "service_notification_log",
            columns: new[] { "tenant_id", "legal_entity_id", "case_id" });

        migrationBuilder.CreateIndex(
            name: "IX_service_notification_log_tenant_id_legal_entity_id_recipien~",
            table: "service_notification_log",
            columns: new[] { "tenant_id", "legal_entity_id", "recipient_id" });

        migrationBuilder.CreateIndex(
            name: "IX_wo_acceptance_evidence_tenant_id_legal_entity_id",
            table: "wo_acceptance_evidence",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_wo_acceptance_evidence_tenant_id_legal_entity_id_work_order~",
            table: "wo_acceptance_evidence",
            columns: new[] { "tenant_id", "legal_entity_id", "work_order_id" });

        migrationBuilder.CreateIndex(
            name: "IX_wo_charge_candidates_tenant_id_legal_entity_id",
            table: "wo_charge_candidates",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_wo_charge_candidates_tenant_id_legal_entity_id_work_order_i~",
            table: "wo_charge_candidates",
            columns: new[] { "tenant_id", "legal_entity_id", "work_order_id", "source_entry_type", "source_entry_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_wo_expense_lines_tenant_id_legal_entity_id",
            table: "wo_expense_lines",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_wo_expense_lines_tenant_id_legal_entity_id_work_order_id",
            table: "wo_expense_lines",
            columns: new[] { "tenant_id", "legal_entity_id", "work_order_id" });

        migrationBuilder.CreateIndex(
            name: "IX_wo_labor_lines_technician_id",
            table: "wo_labor_lines",
            column: "technician_id");

        migrationBuilder.CreateIndex(
            name: "IX_wo_labor_lines_tenant_id_legal_entity_id",
            table: "wo_labor_lines",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_wo_labor_lines_tenant_id_legal_entity_id_work_order_id",
            table: "wo_labor_lines",
            columns: new[] { "tenant_id", "legal_entity_id", "work_order_id" });

        migrationBuilder.CreateIndex(
            name: "IX_wo_part_transactions_tenant_id_legal_entity_id",
            table: "wo_part_transactions",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_wo_part_transactions_tenant_id_legal_entity_id_location_id_~",
            table: "wo_part_transactions",
            columns: new[] { "tenant_id", "legal_entity_id", "location_id", "item_sku", "kind", "status" });

        migrationBuilder.CreateIndex(
            name: "IX_wo_part_transactions_tenant_id_legal_entity_id_work_order_id",
            table: "wo_part_transactions",
            columns: new[] { "tenant_id", "legal_entity_id", "work_order_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "field_sync_batches");

        migrationBuilder.DropTable(
            name: "field_sync_conflicts");

        migrationBuilder.DropTable(
            name: "pm_generations");

        migrationBuilder.DropTable(
            name: "pm_plans");

        migrationBuilder.DropTable(
            name: "service_case_notes");

        migrationBuilder.DropTable(
            name: "service_notification_log");

        migrationBuilder.DropTable(
            name: "service_notification_preferences");

        migrationBuilder.DropTable(
            name: "wo_acceptance_evidence");

        migrationBuilder.DropTable(
            name: "wo_charge_candidates");

        migrationBuilder.DropTable(
            name: "wo_expense_lines");

        migrationBuilder.DropTable(
            name: "wo_labor_lines");

        migrationBuilder.DropTable(
            name: "wo_part_transactions");

        migrationBuilder.DropSequence(
            name: "doc_fsb");

        migrationBuilder.DropSequence(
            name: "doc_pmg");

        migrationBuilder.DropSequence(
            name: "doc_pmp");

        migrationBuilder.DropSequence(
            name: "doc_scno");

        migrationBuilder.DropSequence(
            name: "doc_snl");

        migrationBuilder.DropSequence(
            name: "doc_wae");

        migrationBuilder.DropSequence(
            name: "doc_wcc");

        migrationBuilder.DropSequence(
            name: "doc_wel");

        migrationBuilder.DropSequence(
            name: "doc_wll");

        migrationBuilder.DropSequence(
            name: "doc_wpt");
    }
}
