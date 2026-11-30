using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261130094259_AddAssetsDeepP3 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateSequence(
            name: "doc_adh");

        migrationBuilder.CreateSequence(
            name: "doc_adhe");

        migrationBuilder.CreateSequence(
            name: "doc_aip");

        migrationBuilder.CreateSequence(
            name: "doc_ale");

        migrationBuilder.CreateSequence(
            name: "doc_arr");

        migrationBuilder.CreateSequence(
            name: "doc_arv");

        migrationBuilder.AddColumn<bool>(
            name: "settlement_pending",
            table: "fixed_assets",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "asset_disposal_handoffs",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                external_transaction_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                disposal_event_id = table.Column<string>(type: "text", nullable: false),
                proceeds = table.Column<decimal>(type: "numeric", nullable: false),
                carrying_value = table.Column<decimal>(type: "numeric", nullable: false),
                journal_id = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                payload_hash = table.Column<string>(type: "text", nullable: false),
                correlation_id = table.Column<string>(type: "text", nullable: true),
                receipt_ref = table.Column<string>(type: "text", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_disposal_handoffs", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_disposal_handoffs_asset_events_disposal_event_id",
                    column: x => x.disposal_event_id,
                    principalTable: "asset_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_asset_disposal_handoffs_fixed_assets_asset_id",
                    column: x => x.asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_asset_disposal_handoffs_journals_journal_id",
                    column: x => x.journal_id,
                    principalTable: "journals",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_insurance_policies",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                policy_number = table.Column<string>(type: "text", nullable: false),
                provider = table.Column<string>(type: "text", nullable: false),
                insured_value = table.Column<decimal>(type: "numeric", nullable: false),
                valuation_date = table.Column<DateOnly>(type: "date", nullable: false),
                coverage_scope = table.Column<string>(type: "text", nullable: true),
                evidence_ref = table.Column<string>(type: "text", nullable: true),
                effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_insurance_policies", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_insurance_policies_fixed_assets_asset_id",
                    column: x => x.asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_leases",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                contract_ref = table.Column<string>(type: "text", nullable: false),
                lessor = table.Column<string>(type: "text", nullable: true),
                start_date = table.Column<DateOnly>(type: "date", nullable: false),
                end_date = table.Column<DateOnly>(type: "date", nullable: true),
                effective_date = table.Column<DateOnly>(type: "date", nullable: false),
                book_id = table.Column<string>(type: "text", nullable: false),
                source_version = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_leases", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_leases_asset_books_book_id",
                    column: x => x.book_id,
                    principalTable: "asset_books",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_asset_leases_fixed_assets_asset_id",
                    column: x => x.asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_register_reconciliations",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                book_id = table.Column<string>(type: "text", nullable: false),
                period_id = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                register_cost = table.Column<decimal>(type: "numeric", nullable: false),
                register_accumulated = table.Column<decimal>(type: "numeric", nullable: false),
                ledger_cost = table.Column<decimal>(type: "numeric", nullable: false),
                ledger_accumulated = table.Column<decimal>(type: "numeric", nullable: false),
                variance = table.Column<decimal>(type: "numeric", nullable: false),
                unposted_count = table.Column<int>(type: "integer", nullable: false),
                rejected_count = table.Column<int>(type: "integer", nullable: false),
                out_of_balance_count = table.Column<int>(type: "integer", nullable: false),
                snapshot_id = table.Column<string>(type: "text", nullable: false),
                snapshot_json = table.Column<string>(type: "text", nullable: false),
                prepared_by = table.Column<string>(type: "text", nullable: false),
                prepared_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                reviewed_by = table.Column<string>(type: "text", nullable: true),
                reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_register_reconciliations", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_register_reconciliations_asset_books_book_id",
                    column: x => x.book_id,
                    principalTable: "asset_books",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_revaluations",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                book_id = table.Column<string>(type: "text", nullable: false),
                adjustment_amount = table.Column<decimal>(type: "numeric", nullable: false),
                evidence_ref = table.Column<string>(type: "text", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                journal_id = table.Column<string>(type: "text", nullable: false),
                proposed_by = table.Column<string>(type: "text", nullable: false),
                proposed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                reversal_of_id = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_revaluations", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_revaluations_asset_books_book_id",
                    column: x => x.book_id,
                    principalTable: "asset_books",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_asset_revaluations_asset_revaluations_reversal_of_id",
                    column: x => x.reversal_of_id,
                    principalTable: "asset_revaluations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_asset_revaluations_fixed_assets_asset_id",
                    column: x => x.asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_disposal_handoff_exceptions",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                handoff_id = table.Column<string>(type: "text", nullable: false),
                reason_code = table.Column<string>(type: "text", nullable: false),
                detail = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_disposal_handoff_exceptions", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_disposal_handoff_exceptions_asset_disposal_handoffs_h~",
                    column: x => x.handoff_id,
                    principalTable: "asset_disposal_handoffs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_asset_disposal_handoff_exceptions_handoff_id",
            table: "asset_disposal_handoff_exceptions",
            column: "handoff_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_disposal_handoff_exceptions_tenant_id_legal_entity_id",
            table: "asset_disposal_handoff_exceptions",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_disposal_handoffs_asset_id",
            table: "asset_disposal_handoffs",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_disposal_handoffs_disposal_event_id",
            table: "asset_disposal_handoffs",
            column: "disposal_event_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_disposal_handoffs_journal_id",
            table: "asset_disposal_handoffs",
            column: "journal_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_disposal_handoffs_tenant_id_legal_entity_id",
            table: "asset_disposal_handoffs",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_disposal_handoffs_tenant_id_legal_entity_id_external_~",
            table: "asset_disposal_handoffs",
            columns: new[] { "tenant_id", "legal_entity_id", "external_transaction_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_asset_insurance_policies_asset_id",
            table: "asset_insurance_policies",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_insurance_policies_tenant_id_legal_entity_id",
            table: "asset_insurance_policies",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_insurance_policies_tenant_id_legal_entity_id_asset_id",
            table: "asset_insurance_policies",
            columns: new[] { "tenant_id", "legal_entity_id", "asset_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_leases_asset_id",
            table: "asset_leases",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_leases_book_id",
            table: "asset_leases",
            column: "book_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_leases_tenant_id_legal_entity_id",
            table: "asset_leases",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_register_reconciliations_book_id",
            table: "asset_register_reconciliations",
            column: "book_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_register_reconciliations_tenant_id_legal_entity_id",
            table: "asset_register_reconciliations",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_revaluations_asset_id",
            table: "asset_revaluations",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_revaluations_book_id",
            table: "asset_revaluations",
            column: "book_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_revaluations_reversal_of_id",
            table: "asset_revaluations",
            column: "reversal_of_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_revaluations_tenant_id_legal_entity_id",
            table: "asset_revaluations",
            columns: new[] { "tenant_id", "legal_entity_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "asset_disposal_handoff_exceptions");

        migrationBuilder.DropTable(
            name: "asset_insurance_policies");

        migrationBuilder.DropTable(
            name: "asset_leases");

        migrationBuilder.DropTable(
            name: "asset_register_reconciliations");

        migrationBuilder.DropTable(
            name: "asset_revaluations");

        migrationBuilder.DropTable(
            name: "asset_disposal_handoffs");

        migrationBuilder.DropColumn(
            name: "settlement_pending",
            table: "fixed_assets");

        migrationBuilder.DropSequence(
            name: "doc_adh");

        migrationBuilder.DropSequence(
            name: "doc_adhe");

        migrationBuilder.DropSequence(
            name: "doc_aip");

        migrationBuilder.DropSequence(
            name: "doc_ale");

        migrationBuilder.DropSequence(
            name: "doc_arr");

        migrationBuilder.DropSequence(
            name: "doc_arv");
    }
}
