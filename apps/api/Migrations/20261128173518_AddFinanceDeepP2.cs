using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261128173518_AddFinanceDeepP2 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateSequence(
            name: "doc_tev");

        migrationBuilder.CreateSequence(
            name: "doc_tjr",
            startValue: 3L);

        migrationBuilder.CreateSequence(
            name: "doc_tpf");

        migrationBuilder.CreateSequence(
            name: "doc_trn");

        migrationBuilder.CreateSequence(
            name: "doc_whl");

        migrationBuilder.CreateTable(
            name: "tax_evidences",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<int>(type: "integer", nullable: false),
                jurisdiction_code = table.Column<string>(type: "text", nullable: false),
                counterparty_id = table.Column<string>(type: "text", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false),
                evidence_ref = table.Column<string>(type: "text", nullable: false),
                valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                valid_to = table.Column<DateOnly>(type: "date", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tax_evidences", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "tax_jurisdictions",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                country = table.Column<string>(type: "text", nullable: false),
                rounding_method = table.Column<int>(type: "integer", nullable: false),
                required_facts = table.Column<string[]>(type: "text[]", nullable: false),
                allow_provisional_evidence = table.Column<bool>(type: "boolean", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tax_jurisdictions", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "tax_profiles",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                jurisdiction_code = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                treatment = table.Column<int>(type: "integer", nullable: false),
                tax_code_code = table.Column<string>(type: "text", nullable: false),
                withholding_rate_pct = table.Column<decimal>(type: "numeric", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tax_profiles", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "tax_recovery_classifications",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                journal_id = table.Column<string>(type: "text", nullable: false),
                line_index = table.Column<int>(type: "integer", nullable: false),
                tax_code_id = table.Column<string>(type: "text", nullable: false),
                source_amount = table.Column<decimal>(type: "numeric", nullable: false),
                recoverable_pct = table.Column<decimal>(type: "numeric", nullable: false),
                recoverable_amount = table.Column<decimal>(type: "numeric", nullable: false),
                nonrecoverable_amount = table.Column<decimal>(type: "numeric", nullable: false),
                reason = table.Column<string>(type: "text", nullable: true),
                classified_by = table.Column<string>(type: "text", nullable: false),
                classified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tax_recovery_classifications", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "tax_return_mappings",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                jurisdiction_code = table.Column<string>(type: "text", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                boxes_json = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tax_return_mappings", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "tax_rule_publications",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                rate_pct = table.Column<decimal>(type: "numeric", nullable: false),
                basis = table.Column<int>(type: "integer", nullable: false),
                recoverable = table.Column<bool>(type: "boolean", nullable: false),
                effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                reason = table.Column<string>(type: "text", nullable: true),
                status = table.Column<int>(type: "integer", nullable: false),
                prepared_by = table.Column<string>(type: "text", nullable: false),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                published_revision_id = table.Column<string>(type: "text", nullable: true),
                impact_json = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tax_rule_publications", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "tax_workpapers",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                period_id = table.Column<string>(type: "text", nullable: false),
                mapping_id = table.Column<string>(type: "text", nullable: false),
                mapping_version = table.Column<int>(type: "integer", nullable: false),
                jurisdiction_code = table.Column<string>(type: "text", nullable: false),
                boxes_json = table.Column<string>(type: "text", nullable: false),
                source_count = table.Column<int>(type: "integer", nullable: false),
                total = table.Column<decimal>(type: "numeric", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tax_workpapers", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "withholding_liabilities",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                payment_ref = table.Column<string>(type: "text", nullable: false),
                jurisdiction_code = table.Column<string>(type: "text", nullable: false),
                counterparty_id = table.Column<string>(type: "text", nullable: false),
                basis = table.Column<decimal>(type: "numeric", nullable: false),
                rate_pct = table.Column<decimal>(type: "numeric", nullable: false),
                withheld = table.Column<decimal>(type: "numeric", nullable: false),
                method = table.Column<int>(type: "integer", nullable: false),
                certificate_ref = table.Column<string>(type: "text", nullable: false),
                computed_by = table.Column<string>(type: "text", nullable: false),
                computed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_withholding_liabilities", x => x.id);
            });

        migrationBuilder.InsertData(
            table: "tax_jurisdictions",
            columns: new[] { "id", "allow_provisional_evidence", "code", "country", "created_at", "created_by", "legal_entity_id", "name", "required_facts", "rounding_method", "tenant_id" },
            values: new object[,]
            {
                { "TJR-0001", false, "BD", "BD", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "system", "LE-001", "Bangladesh (NBR)", new[] { "place_of_supply", "registration" }, 0, "T-001" },
                { "TJR-0002", true, "XS", "XS", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "system", "LE-001", "Cross-border test desk", new string[0], 1, "T-001" }
            });

        migrationBuilder.CreateIndex(
            name: "IX_tax_evidences_tenant_id_legal_entity_id",
            table: "tax_evidences",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_evidences_tenant_id_legal_entity_id_counterparty_id",
            table: "tax_evidences",
            columns: new[] { "tenant_id", "legal_entity_id", "counterparty_id" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_evidences_tenant_id_legal_entity_id_evidence_ref",
            table: "tax_evidences",
            columns: new[] { "tenant_id", "legal_entity_id", "evidence_ref" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_tax_jurisdictions_tenant_id_legal_entity_id",
            table: "tax_jurisdictions",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_jurisdictions_tenant_id_legal_entity_id_code",
            table: "tax_jurisdictions",
            columns: new[] { "tenant_id", "legal_entity_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_tax_jurisdictions_tenant_id_legal_entity_id_country",
            table: "tax_jurisdictions",
            columns: new[] { "tenant_id", "legal_entity_id", "country" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_profiles_tenant_id_legal_entity_id",
            table: "tax_profiles",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_profiles_tenant_id_legal_entity_id_jurisdiction_code",
            table: "tax_profiles",
            columns: new[] { "tenant_id", "legal_entity_id", "jurisdiction_code" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_recovery_classifications_tenant_id_legal_entity_id",
            table: "tax_recovery_classifications",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_recovery_classifications_tenant_id_legal_entity_id_jour~",
            table: "tax_recovery_classifications",
            columns: new[] { "tenant_id", "legal_entity_id", "journal_id" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_return_mappings_tenant_id_legal_entity_id",
            table: "tax_return_mappings",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_return_mappings_tenant_id_legal_entity_id_jurisdiction_~",
            table: "tax_return_mappings",
            columns: new[] { "tenant_id", "legal_entity_id", "jurisdiction_code", "version" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_tax_rule_publications_tenant_id_legal_entity_id_code",
            table: "tax_rule_publications",
            columns: new[] { "tenant_id", "legal_entity_id", "code" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_rule_publications_tenant_id_legal_entity_id_status",
            table: "tax_rule_publications",
            columns: new[] { "tenant_id", "legal_entity_id", "status" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_workpapers_tenant_id_legal_entity_id",
            table: "tax_workpapers",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_tax_workpapers_tenant_id_legal_entity_id_period_id",
            table: "tax_workpapers",
            columns: new[] { "tenant_id", "legal_entity_id", "period_id" });

        migrationBuilder.CreateIndex(
            name: "IX_withholding_liabilities_tenant_id_legal_entity_id",
            table: "withholding_liabilities",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_withholding_liabilities_tenant_id_legal_entity_id_payment_r~",
            table: "withholding_liabilities",
            columns: new[] { "tenant_id", "legal_entity_id", "payment_ref" });

        migrationBuilder.InsertData(
            table: "finance_settings",
            columns: new[] { "id", "effective_from", "key", "legal_entity_id", "tenant_id", "updated_at", "updated_by", "value" },
            values: new object[,]
            {
                { "FS-accounting-basis", new DateOnly(2026, 1, 1), "finance.accounting_basis", "LE-001", "T-001", null, null, "Accrual" },
                { "FS-tax-point", new DateOnly(2026, 1, 1), "finance.tax_point", "LE-001", "T-001", null, null, "InvoiceDate" }
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DeleteData(
            table: "finance_settings",
            keyColumn: "id",
            keyValue: "FS-accounting-basis");

        migrationBuilder.DeleteData(
            table: "finance_settings",
            keyColumn: "id",
            keyValue: "FS-tax-point");
        migrationBuilder.DropTable(
            name: "tax_evidences");

        migrationBuilder.DropTable(
            name: "tax_jurisdictions");

        migrationBuilder.DropTable(
            name: "tax_profiles");

        migrationBuilder.DropTable(
            name: "tax_recovery_classifications");

        migrationBuilder.DropTable(
            name: "tax_return_mappings");

        migrationBuilder.DropTable(
            name: "tax_rule_publications");

        migrationBuilder.DropTable(
            name: "tax_workpapers");

        migrationBuilder.DropTable(
            name: "withholding_liabilities");

        migrationBuilder.DropSequence(
            name: "doc_tev");

        migrationBuilder.DropSequence(
            name: "doc_tjr");

        migrationBuilder.DropSequence(
            name: "doc_tpf");

        migrationBuilder.DropSequence(
            name: "doc_trn");

        migrationBuilder.DropSequence(
            name: "doc_whl");
    }
}
