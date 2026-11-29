using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261129081225_AddFinanceDeepP4 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateSequence(
            name: "doc_can");

        migrationBuilder.CreateSequence(
            name: "doc_crn");

        migrationBuilder.CreateSequence(
            name: "doc_glr");

        migrationBuilder.CreateSequence(
            name: "doc_ral");

        migrationBuilder.CreateSequence(
            name: "doc_rjt");

        migrationBuilder.CreateTable(
            name: "credit_notes",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                invoice_id = table.Column<string>(type: "text", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false),
                sub_total = table.Column<decimal>(type: "numeric", nullable: false),
                tax_total = table.Column<decimal>(type: "numeric", nullable: false),
                total = table.Column<decimal>(type: "numeric", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                journal_id = table.Column<string>(type: "text", nullable: true),
                issued_by = table.Column<string>(type: "text", nullable: true),
                issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_credit_notes", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "gl_reconciliation_exceptions",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                batch_id = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                source_id = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                note = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_gl_reconciliation_exceptions", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "gl_reconciliations",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                subledger = table.Column<int>(type: "integer", nullable: false),
                control_account = table.Column<string>(type: "text", nullable: false),
                period_id = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                subledger_totals_json = table.Column<string>(type: "text", nullable: false),
                gl_totals_json = table.Column<string>(type: "text", nullable: false),
                exception_count = table.Column<int>(type: "integer", nullable: false),
                prepared_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                reconciled_by = table.Column<string>(type: "text", nullable: true),
                reconciled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_gl_reconciliations", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "invoice_cancellations",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                invoice_id = table.Column<string>(type: "text", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false),
                sub_total = table.Column<decimal>(type: "numeric", nullable: false),
                tax_total = table.Column<decimal>(type: "numeric", nullable: false),
                total = table.Column<decimal>(type: "numeric", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                journal_id = table.Column<string>(type: "text", nullable: false),
                cancelled_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_invoice_cancellations", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "receipt_allocations",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<int>(type: "integer", nullable: false),
                receipt_candidate_id = table.Column<string>(type: "text", nullable: false),
                invoice_id = table.Column<string>(type: "text", nullable: true),
                target_ref = table.Column<string>(type: "text", nullable: true),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                amount_settled = table.Column<decimal>(type: "numeric", nullable: true),
                settled_currency = table.Column<string>(type: "text", nullable: true),
                rate_used = table.Column<decimal>(type: "numeric", nullable: true),
                exchange_difference = table.Column<decimal>(type: "numeric", nullable: true),
                reason = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                prepared_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                journal_id = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_receipt_allocations", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "recurring_journal_generations",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                template_id = table.Column<string>(type: "text", nullable: false),
                template_version = table.Column<int>(type: "integer", nullable: false),
                period_key = table.Column<string>(type: "text", nullable: false),
                scheduled_date = table.Column<DateOnly>(type: "date", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                journal_id = table.Column<string>(type: "text", nullable: true),
                note = table.Column<string>(type: "text", nullable: true),
                generated_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recurring_journal_generations", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "recurring_journal_templates",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                memo = table.Column<string>(type: "text", nullable: false),
                lines_json = table.Column<string>(type: "text", nullable: false),
                start_period = table.Column<string>(type: "text", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recurring_journal_templates", x => x.id);
            });

        migrationBuilder.InsertData(
            table: "accounts",
            columns: new[] { "id", "code", "created_at", "created_by", "direct_posting_allowed", "legal_entity_id", "name", "normal_balance", "tenant_id", "type", "version" },
            values: new object[,]
            {
                { "ACC-1000", "1000", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "system", true, "LE-001", "Cash at Bank", 0, "T-001", 0, 1 },
                { "ACC-2400", "2400", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "system", true, "LE-001", "Unapplied Customer Cash", 1, "T-001", 1, 1 }
            });

        migrationBuilder.CreateIndex(
            name: "IX_credit_notes_tenant_id_legal_entity_id",
            table: "credit_notes",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_credit_notes_tenant_id_legal_entity_id_invoice_id",
            table: "credit_notes",
            columns: new[] { "tenant_id", "legal_entity_id", "invoice_id" });

        migrationBuilder.CreateIndex(
            name: "IX_gl_reconciliation_exceptions_tenant_id_legal_entity_id",
            table: "gl_reconciliation_exceptions",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_gl_reconciliation_exceptions_tenant_id_legal_entity_id_batc~",
            table: "gl_reconciliation_exceptions",
            columns: new[] { "tenant_id", "legal_entity_id", "batch_id" });

        migrationBuilder.CreateIndex(
            name: "IX_gl_reconciliations_tenant_id_legal_entity_id",
            table: "gl_reconciliations",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_gl_reconciliations_tenant_id_legal_entity_id_period_id",
            table: "gl_reconciliations",
            columns: new[] { "tenant_id", "legal_entity_id", "period_id" });

        migrationBuilder.CreateIndex(
            name: "IX_invoice_cancellations_tenant_id_legal_entity_id",
            table: "invoice_cancellations",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_invoice_cancellations_tenant_id_legal_entity_id_invoice_id",
            table: "invoice_cancellations",
            columns: new[] { "tenant_id", "legal_entity_id", "invoice_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_receipt_allocations_tenant_id_legal_entity_id",
            table: "receipt_allocations",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_receipt_allocations_tenant_id_legal_entity_id_invoice_id",
            table: "receipt_allocations",
            columns: new[] { "tenant_id", "legal_entity_id", "invoice_id" });

        migrationBuilder.CreateIndex(
            name: "IX_receipt_allocations_tenant_id_legal_entity_id_receipt_candi~",
            table: "receipt_allocations",
            columns: new[] { "tenant_id", "legal_entity_id", "receipt_candidate_id" });

        migrationBuilder.CreateIndex(
            name: "IX_recurring_journal_generations_tenant_id_legal_entity_id",
            table: "recurring_journal_generations",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_recurring_journal_generations_tenant_id_legal_entity_id_tem~",
            table: "recurring_journal_generations",
            columns: new[] { "tenant_id", "legal_entity_id", "template_id" });

        migrationBuilder.CreateIndex(
            name: "IX_recurring_journal_templates_tenant_id_legal_entity_id",
            table: "recurring_journal_templates",
            columns: new[] { "tenant_id", "legal_entity_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "credit_notes");

        migrationBuilder.DropTable(
            name: "gl_reconciliation_exceptions");

        migrationBuilder.DropTable(
            name: "gl_reconciliations");

        migrationBuilder.DropTable(
            name: "invoice_cancellations");

        migrationBuilder.DropTable(
            name: "receipt_allocations");

        migrationBuilder.DropTable(
            name: "recurring_journal_generations");

        migrationBuilder.DropTable(
            name: "recurring_journal_templates");

        migrationBuilder.DeleteData(
            table: "accounts",
            keyColumn: "id",
            keyValue: "ACC-1000");

        migrationBuilder.DeleteData(
            table: "accounts",
            keyColumn: "id",
            keyValue: "ACC-2400");

        migrationBuilder.DropSequence(
            name: "doc_can");

        migrationBuilder.DropSequence(
            name: "doc_crn");

        migrationBuilder.DropSequence(
            name: "doc_glr");

        migrationBuilder.DropSequence(
            name: "doc_ral");

        migrationBuilder.DropSequence(
            name: "doc_rjt");
    }
}
