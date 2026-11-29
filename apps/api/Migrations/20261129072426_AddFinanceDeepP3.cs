using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261129072426_AddFinanceDeepP3 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateSequence(
            name: "doc_apv");

        migrationBuilder.CreateSequence(
            name: "doc_ppp");

        migrationBuilder.CreateSequence(
            name: "doc_pri");

        migrationBuilder.CreateSequence(
            name: "doc_sad");

        migrationBuilder.CreateTable(
            name: "invoice_matches",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                invoice_id = table.Column<string>(type: "text", nullable: false),
                po_id = table.Column<string>(type: "text", nullable: false),
                qty_ordered = table.Column<decimal>(type: "numeric", nullable: false),
                qty_accepted = table.Column<decimal>(type: "numeric", nullable: false),
                qty_invoiced = table.Column<decimal>(type: "numeric", nullable: false),
                qty_tolerance_pct = table.Column<decimal>(type: "numeric", nullable: false),
                price_variance_pct = table.Column<decimal>(type: "numeric", nullable: false),
                price_tolerance_pct = table.Column<decimal>(type: "numeric", nullable: false),
                result = table.Column<int>(type: "integer", nullable: false),
                hold_reason = table.Column<string>(type: "text", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_invoice_matches", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "payment_instructions",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                proposal_id = table.Column<string>(type: "text", nullable: false),
                invoice_id = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                external_ref = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                provider_reason = table.Column<string>(type: "text", nullable: true),
                emergency = table.Column<bool>(type: "boolean", nullable: false),
                released_by = table.Column<string>(type: "text", nullable: false),
                released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_instructions", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "payment_proposals",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                bank_account = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                prepared_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                emergency_reason = table.Column<string>(type: "text", nullable: true),
                emergency_by = table.Column<string>(type: "text", nullable: true),
                emergency_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_proposals", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "payment_reconciliation_exceptions",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                instruction_id = table.Column<string>(type: "text", nullable: false),
                proposal_id = table.Column<string>(type: "text", nullable: false),
                invoice_id = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                provider_reason = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_reconciliation_exceptions", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "supplier_adjustments",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                invoice_id = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<int>(type: "integer", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                tax_amount = table.Column<decimal>(type: "numeric", nullable: false),
                applied_amount = table.Column<decimal>(type: "numeric", nullable: false),
                unapplied_amount = table.Column<decimal>(type: "numeric", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false),
                tax_treatment_override = table.Column<string>(type: "text", nullable: true),
                status = table.Column<int>(type: "integer", nullable: false),
                prepared_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                journal_id = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_supplier_adjustments", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "supplier_invoices",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                supplier_id = table.Column<string>(type: "text", nullable: false),
                supplier_document_no = table.Column<string>(type: "text", nullable: false),
                invoice_date = table.Column<DateOnly>(type: "date", nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                amount_net = table.Column<decimal>(type: "numeric", nullable: false),
                tax_amount = table.Column<decimal>(type: "numeric", nullable: false),
                amount_total = table.Column<decimal>(type: "numeric", nullable: false),
                po_id = table.Column<string>(type: "text", nullable: true),
                status = table.Column<int>(type: "integer", nullable: false),
                tax_resolution = table.Column<int>(type: "integer", nullable: false),
                tax_jurisdiction_code = table.Column<string>(type: "text", nullable: true),
                tax_code_code = table.Column<string>(type: "text", nullable: true),
                reverse_charge = table.Column<bool>(type: "boolean", nullable: false),
                discount_days = table.Column<int>(type: "integer", nullable: false),
                discount_pct = table.Column<decimal>(type: "numeric", nullable: false),
                duplicate_of_id = table.Column<string>(type: "text", nullable: true),
                duplicate_override_reason = table.Column<string>(type: "text", nullable: true),
                duplicate_override_by = table.Column<string>(type: "text", nullable: true),
                duplicate_override_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                tax_flag_reason = table.Column<string>(type: "text", nullable: true),
                hold_reason = table.Column<string>(type: "text", nullable: true),
                prepared_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                journal_id = table.Column<string>(type: "text", nullable: true),
                settled_by = table.Column<string>(type: "text", nullable: true),
                settled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_supplier_invoices", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "supplier_tax_registrations",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                supplier_id = table.Column<string>(type: "text", nullable: false),
                jurisdiction_code = table.Column<string>(type: "text", nullable: false),
                registration_no = table.Column<string>(type: "text", nullable: false),
                valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                valid_to = table.Column<DateOnly>(type: "date", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_supplier_tax_registrations", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "payment_proposal_items",
            columns: table => new
            {
                proposal_id = table.Column<string>(type: "text", nullable: false),
                line_no = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                invoice_id = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                discount_amount = table.Column<decimal>(type: "numeric", nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: true),
                tenant_id = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_proposal_items", x => new { x.proposal_id, x.line_no });
                table.ForeignKey(
                    name: "FK_payment_proposal_items_payment_proposals_proposal_id",
                    column: x => x.proposal_id,
                    principalTable: "payment_proposals",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "supplier_invoice_lines",
            columns: table => new
            {
                invoice_id = table.Column<string>(type: "text", nullable: false),
                line_no = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                item_sku = table.Column<string>(type: "text", nullable: false),
                description = table.Column<string>(type: "text", nullable: false),
                qty = table.Column<decimal>(type: "numeric", nullable: false),
                unit_price = table.Column<decimal>(type: "numeric", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                account_code = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: true),
                tenant_id = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_supplier_invoice_lines", x => new { x.invoice_id, x.line_no });
                table.ForeignKey(
                    name: "FK_supplier_invoice_lines_supplier_invoices_invoice_id",
                    column: x => x.invoice_id,
                    principalTable: "supplier_invoices",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_invoice_matches_tenant_id_legal_entity_id",
            table: "invoice_matches",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_invoice_matches_tenant_id_legal_entity_id_invoice_id",
            table: "invoice_matches",
            columns: new[] { "tenant_id", "legal_entity_id", "invoice_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_payment_instructions_tenant_id_legal_entity_id",
            table: "payment_instructions",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_payment_instructions_tenant_id_legal_entity_id_external_ref",
            table: "payment_instructions",
            columns: new[] { "tenant_id", "legal_entity_id", "external_ref" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_payment_instructions_tenant_id_legal_entity_id_proposal_id",
            table: "payment_instructions",
            columns: new[] { "tenant_id", "legal_entity_id", "proposal_id" });

        migrationBuilder.CreateIndex(
            name: "IX_payment_proposal_items_proposal_id",
            table: "payment_proposal_items",
            column: "proposal_id");

        migrationBuilder.CreateIndex(
            name: "IX_payment_proposal_items_tenant_id_legal_entity_id",
            table: "payment_proposal_items",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_payment_proposals_tenant_id_legal_entity_id",
            table: "payment_proposals",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_payment_proposals_tenant_id_legal_entity_id_status",
            table: "payment_proposals",
            columns: new[] { "tenant_id", "legal_entity_id", "status" });

        migrationBuilder.CreateIndex(
            name: "IX_payment_reconciliation_exceptions_tenant_id_legal_entity_id",
            table: "payment_reconciliation_exceptions",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_payment_reconciliation_exceptions_tenant_id_legal_entity_id~",
            table: "payment_reconciliation_exceptions",
            columns: new[] { "tenant_id", "legal_entity_id", "invoice_id" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_adjustments_tenant_id_legal_entity_id",
            table: "supplier_adjustments",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_adjustments_tenant_id_legal_entity_id_invoice_id",
            table: "supplier_adjustments",
            columns: new[] { "tenant_id", "legal_entity_id", "invoice_id" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_adjustments_tenant_id_legal_entity_id_status",
            table: "supplier_adjustments",
            columns: new[] { "tenant_id", "legal_entity_id", "status" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_invoice_lines_invoice_id",
            table: "supplier_invoice_lines",
            column: "invoice_id");

        migrationBuilder.CreateIndex(
            name: "IX_supplier_invoice_lines_tenant_id_legal_entity_id",
            table: "supplier_invoice_lines",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_invoices_supplier_id",
            table: "supplier_invoices",
            column: "supplier_id");

        migrationBuilder.CreateIndex(
            name: "IX_supplier_invoices_tenant_id_legal_entity_id",
            table: "supplier_invoices",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_invoices_tenant_id_legal_entity_id_duplicate_of_id",
            table: "supplier_invoices",
            columns: new[] { "tenant_id", "legal_entity_id", "duplicate_of_id" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_invoices_tenant_id_legal_entity_id_status",
            table: "supplier_invoices",
            columns: new[] { "tenant_id", "legal_entity_id", "status" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_invoices_tenant_id_legal_entity_id_supplier_id",
            table: "supplier_invoices",
            columns: new[] { "tenant_id", "legal_entity_id", "supplier_id" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_invoices_tenant_id_legal_entity_id_supplier_id_sup~",
            table: "supplier_invoices",
            columns: new[] { "tenant_id", "legal_entity_id", "supplier_id", "supplier_document_no" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_tax_registrations_tenant_id_legal_entity_id",
            table: "supplier_tax_registrations",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_tax_registrations_tenant_id_legal_entity_id_jurisd~",
            table: "supplier_tax_registrations",
            columns: new[] { "tenant_id", "legal_entity_id", "jurisdiction_code" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_tax_registrations_tenant_id_legal_entity_id_suppli~",
            table: "supplier_tax_registrations",
            columns: new[] { "tenant_id", "legal_entity_id", "supplier_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "invoice_matches");

        migrationBuilder.DropTable(
            name: "payment_instructions");

        migrationBuilder.DropTable(
            name: "payment_proposal_items");

        migrationBuilder.DropTable(
            name: "payment_reconciliation_exceptions");

        migrationBuilder.DropTable(
            name: "supplier_adjustments");

        migrationBuilder.DropTable(
            name: "supplier_invoice_lines");

        migrationBuilder.DropTable(
            name: "supplier_tax_registrations");

        migrationBuilder.DropTable(
            name: "payment_proposals");

        migrationBuilder.DropTable(
            name: "supplier_invoices");

        migrationBuilder.DropSequence(
            name: "doc_apv");

        migrationBuilder.DropSequence(
            name: "doc_ppp");

        migrationBuilder.DropSequence(
            name: "doc_pri");

        migrationBuilder.DropSequence(
            name: "doc_sad");
    }
}
