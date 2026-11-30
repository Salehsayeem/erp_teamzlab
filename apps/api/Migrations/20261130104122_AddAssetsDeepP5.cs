using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261130104122_AddAssetsDeepP5 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateSequence(
            name: "doc_pbr");

        migrationBuilder.CreateSequence(
            name: "doc_pcc");

        migrationBuilder.CreateSequence(
            name: "doc_pms");

        migrationBuilder.CreateSequence(
            name: "doc_prc");

        migrationBuilder.CreateSequence(
            name: "doc_rrb");

        migrationBuilder.CreateSequence(
            name: "doc_tbr");

        migrationBuilder.CreateSequence(
            name: "doc_tcl");

        migrationBuilder.AddColumn<bool>(
            name: "billable",
            table: "project_time_entries",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "project_currency_conversions",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                conversion_date = table.Column<DateOnly>(type: "date", nullable: false),
                source_amount = table.Column<decimal>(type: "numeric", nullable: false),
                source_currency = table.Column<string>(type: "text", nullable: false),
                target_amount = table.Column<decimal>(type: "numeric", nullable: false),
                target_currency = table.Column<string>(type: "text", nullable: false),
                rate_ref = table.Column<string>(type: "text", nullable: true),
                rate_date = table.Column<DateOnly>(type: "date", nullable: true),
                reason = table.Column<int>(type: "integer", nullable: false),
                revaluation_of_id = table.Column<string>(type: "text", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_currency_conversions", x => x.id);
                table.ForeignKey(
                    name: "FK_project_currency_conversions_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_milestones",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                contract_version = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: true),
                percentage = table.Column<decimal>(type: "numeric", nullable: true),
                due_rule = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                evidence_type = table.Column<string>(type: "text", nullable: true),
                evidence_ref = table.Column<string>(type: "text", nullable: true),
                evidenced_at = table.Column<DateOnly>(type: "date", nullable: true),
                evidence_revoked_by = table.Column<string>(type: "text", nullable: true),
                evidence_revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                evidence_revoked_reason = table.Column<string>(type: "text", nullable: true),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_milestones", x => x.id);
                table.ForeignKey(
                    name: "FK_project_milestones_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_rate_cards",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                contract_version = table.Column<string>(type: "text", nullable: false),
                role = table.Column<string>(type: "text", nullable: false),
                rate = table.Column<decimal>(type: "numeric", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                precedence = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_rate_cards", x => x.id);
                table.ForeignKey(
                    name: "FK_project_rate_cards_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "revrec_batches",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                batch_key = table.Column<string>(type: "text", nullable: false),
                contract_version = table.Column<string>(type: "text", nullable: true),
                period_start = table.Column<DateOnly>(type: "date", nullable: true),
                period_end = table.Column<DateOnly>(type: "date", nullable: true),
                events_json = table.Column<string>(type: "text", nullable: false),
                excluded_json = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_revrec_batches", x => x.id);
                table.ForeignKey(
                    name: "FK_revrec_batches_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "tm_billing_runs",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                contract_version = table.Column<string>(type: "text", nullable: false),
                period_start = table.Column<DateOnly>(type: "date", nullable: false),
                period_end = table.Column<DateOnly>(type: "date", nullable: false),
                cap_amount = table.Column<decimal>(type: "numeric", nullable: true),
                applied_amount = table.Column<decimal>(type: "numeric", nullable: false),
                cap_balance = table.Column<decimal>(type: "numeric", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tm_billing_runs", x => x.id);
                table.ForeignKey(
                    name: "FK_tm_billing_runs_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_billing_requests",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                milestone_id = table.Column<string>(type: "text", nullable: false),
                contract_version = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                requested_by = table.Column<string>(type: "text", nullable: false),
                requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_billing_requests", x => x.id);
                table.ForeignKey(
                    name: "FK_project_billing_requests_project_milestones_milestone_id",
                    column: x => x.milestone_id,
                    principalTable: "project_milestones",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_project_billing_requests_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "tm_charge_lines",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                run_id = table.Column<string>(type: "text", nullable: false),
                source_type = table.Column<int>(type: "integer", nullable: false),
                source_id = table.Column<string>(type: "text", nullable: false),
                service_date = table.Column<DateOnly>(type: "date", nullable: false),
                rate_card_id = table.Column<string>(type: "text", nullable: true),
                rate = table.Column<decimal>(type: "numeric", nullable: true),
                quantity = table.Column<decimal>(type: "numeric", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tm_charge_lines", x => x.id);
                table.ForeignKey(
                    name: "FK_tm_charge_lines_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_tm_charge_lines_tm_billing_runs_run_id",
                    column: x => x.run_id,
                    principalTable: "tm_billing_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_project_billing_requests_milestone_id",
            table: "project_billing_requests",
            column: "milestone_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_billing_requests_project_id",
            table: "project_billing_requests",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_billing_requests_tenant_id_legal_entity_id_mileston~",
            table: "project_billing_requests",
            columns: new[] { "tenant_id", "legal_entity_id", "milestone_id", "contract_version" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_project_currency_conversions_project_id",
            table: "project_currency_conversions",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_currency_conversions_revaluation_of_id",
            table: "project_currency_conversions",
            column: "revaluation_of_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_currency_conversions_tenant_id_legal_entity_id_proj~",
            table: "project_currency_conversions",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id" });

        migrationBuilder.CreateIndex(
            name: "IX_project_milestones_project_id",
            table: "project_milestones",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_milestones_tenant_id_legal_entity_id_project_id_con~",
            table: "project_milestones",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id", "contract_version" });

        migrationBuilder.CreateIndex(
            name: "IX_project_rate_cards_project_id",
            table: "project_rate_cards",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_rate_cards_tenant_id_legal_entity_id_project_id_con~",
            table: "project_rate_cards",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id", "contract_version", "role" });

        migrationBuilder.CreateIndex(
            name: "IX_revrec_batches_project_id",
            table: "revrec_batches",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_revrec_batches_tenant_id_legal_entity_id_project_id_batch_k~",
            table: "revrec_batches",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id", "batch_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_tm_billing_runs_project_id",
            table: "tm_billing_runs",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_tm_billing_runs_tenant_id_legal_entity_id_project_id",
            table: "tm_billing_runs",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id" });

        migrationBuilder.CreateIndex(
            name: "IX_tm_charge_lines_project_id",
            table: "tm_charge_lines",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_tm_charge_lines_run_id",
            table: "tm_charge_lines",
            column: "run_id");

        migrationBuilder.CreateIndex(
            name: "IX_tm_charge_lines_tenant_id_legal_entity_id_project_id_source~",
            table: "tm_charge_lines",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id", "source_type", "source_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "project_billing_requests");

        migrationBuilder.DropTable(
            name: "project_currency_conversions");

        migrationBuilder.DropTable(
            name: "project_rate_cards");

        migrationBuilder.DropTable(
            name: "revrec_batches");

        migrationBuilder.DropTable(
            name: "tm_charge_lines");

        migrationBuilder.DropTable(
            name: "project_milestones");

        migrationBuilder.DropTable(
            name: "tm_billing_runs");

        migrationBuilder.DropColumn(
            name: "billable",
            table: "project_time_entries");

        migrationBuilder.DropSequence(
            name: "doc_pbr");

        migrationBuilder.DropSequence(
            name: "doc_pcc");

        migrationBuilder.DropSequence(
            name: "doc_pms");

        migrationBuilder.DropSequence(
            name: "doc_prc");

        migrationBuilder.DropSequence(
            name: "doc_rrb");

        migrationBuilder.DropSequence(
            name: "doc_tbr");

        migrationBuilder.DropSequence(
            name: "doc_tcl");
    }
}
