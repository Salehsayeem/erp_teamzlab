using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261129140812_AddAssetsDeepP1 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_depreciation_runs_tenant_id_legal_entity_id_period_id",
            table: "depreciation_runs");

        migrationBuilder.CreateSequence(
            name: "doc_abk",
            startValue: 2L);

        migrationBuilder.CreateSequence(
            name: "doc_atp");

        migrationBuilder.CreateSequence(
            name: "doc_drs");

        migrationBuilder.CreateSequence(
            name: "doc_lra");

        migrationBuilder.AddColumn<string>(
            name: "book_id",
            table: "depreciation_runs",
            type: "text",
            nullable: false,
            defaultValue: "ABK-0001");

        migrationBuilder.CreateTable(
            name: "asset_books",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                basis = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_books", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "asset_book_policies",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                book_id = table.Column<string>(type: "text", nullable: false),
                effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                method = table.Column<int>(type: "integer", nullable: false),
                useful_life_months = table.Column<int>(type: "integer", nullable: false),
                rate = table.Column<decimal>(type: "numeric", nullable: false),
                residual_rate = table.Column<decimal>(type: "numeric", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_book_policies", x => new { x.tenant_id, x.legal_entity_id, x.book_id, x.effective_from });
                table.ForeignKey(
                    name: "FK_asset_book_policies_asset_books_book_id",
                    column: x => x.book_id,
                    principalTable: "asset_books",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_life_reassessments",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                book_id = table.Column<string>(type: "text", nullable: false),
                effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                new_useful_life_months = table.Column<int>(type: "integer", nullable: false),
                new_residual_rate = table.Column<decimal>(type: "numeric", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                proposed_by = table.Column<string>(type: "text", nullable: false),
                proposed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                prior_useful_life_months = table.Column<int>(type: "integer", nullable: false),
                prior_residual_rate = table.Column<decimal>(type: "numeric", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_life_reassessments", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_life_reassessments_asset_books_book_id",
                    column: x => x.book_id,
                    principalTable: "asset_books",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_asset_life_reassessments_fixed_assets_asset_id",
                    column: x => x.asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_tax_profiles",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                book_id = table.Column<string>(type: "text", nullable: false),
                jurisdiction = table.Column<string>(type: "text", nullable: false),
                profile_version = table.Column<string>(type: "text", nullable: false),
                convention = table.Column<string>(type: "text", nullable: false),
                effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_tax_profiles", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_tax_profiles_asset_books_book_id",
                    column: x => x.book_id,
                    principalTable: "asset_books",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_asset_tax_profiles_fixed_assets_asset_id",
                    column: x => x.asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "depreciation_schedules",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                book_id = table.Column<string>(type: "text", nullable: false),
                period_id = table.Column<string>(type: "text", nullable: false),
                period_start = table.Column<DateOnly>(type: "date", nullable: false),
                basis = table.Column<decimal>(type: "numeric", nullable: false),
                method_version = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                journal_id = table.Column<string>(type: "text", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_depreciation_schedules", x => x.id);
                table.ForeignKey(
                    name: "FK_depreciation_schedules_asset_books_book_id",
                    column: x => x.book_id,
                    principalTable: "asset_books",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_depreciation_schedules_fixed_assets_asset_id",
                    column: x => x.asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.InsertData(
            table: "asset_books",
            columns: new[] { "id", "basis", "code", "created_at", "created_by", "currency", "legal_entity_id", "name", "tenant_id" },
            values: new object[] { "ABK-0001", "corporate", "CORPORATE", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "system", "BDT", "LE-001", "Corporate Book", "T-001" });

        migrationBuilder.UpdateData(
            table: "roles",
            keyColumn: "id",
            keyValue: "R-ASSETS",
            column: "permissions",
            value: new[] { "assets:read", "assets:write", "assets:approve", "projects:write", "projects:approve", "cases:write", "cases:read", "projects:read", "cases:approve", "swo:write", "swo:approve", "pmb:write" });

        migrationBuilder.InsertData(
            table: "roles",
            columns: new[] { "id", "legal_entity_id", "name", "permissions", "tenant_id" },
            values: new object[] { "R-ASSETS2", "LE-001", "assets_maker", new[] { "assets:read", "assets:write", "projects:read", "projects:write", "cases:read", "cases:write", "swo:write" }, "T-001" });

        migrationBuilder.InsertData(
            table: "users",
            columns: new[] { "id", "active", "display_name", "email", "legal_entity_id", "tenant_id" },
            values: new object[] { "U-016", true, "Assets Checker", "assets-checker@teamzlab.dev", "LE-001", "T-001" });

        migrationBuilder.InsertData(
            table: "asset_book_policies",
            columns: new[] { "book_id", "effective_from", "legal_entity_id", "tenant_id", "method", "rate", "residual_rate", "useful_life_months" },
            values: new object[] { "ABK-0001", new DateOnly(2026, 1, 1), "LE-001", "T-001", 0, 0m, 0m, 60 });

        migrationBuilder.InsertData(
            table: "memberships",
            columns: new[] { "legal_entity_id", "tenant_id", "user_id", "role_id" },
            values: new object[] { "LE-001", "T-001", "U-016", "R-ASSETS2" });

        migrationBuilder.CreateIndex(
            name: "IX_depreciation_runs_tenant_id_legal_entity_id_book_id_period_~",
            table: "depreciation_runs",
            columns: new[] { "tenant_id", "legal_entity_id", "book_id", "period_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_asset_book_policies_book_id",
            table: "asset_book_policies",
            column: "book_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_books_tenant_id_legal_entity_id",
            table: "asset_books",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_books_tenant_id_legal_entity_id_code",
            table: "asset_books",
            columns: new[] { "tenant_id", "legal_entity_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_asset_life_reassessments_asset_id",
            table: "asset_life_reassessments",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_life_reassessments_book_id",
            table: "asset_life_reassessments",
            column: "book_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_life_reassessments_tenant_id_legal_entity_id",
            table: "asset_life_reassessments",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_tax_profiles_asset_id",
            table: "asset_tax_profiles",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_tax_profiles_book_id",
            table: "asset_tax_profiles",
            column: "book_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_tax_profiles_tenant_id_legal_entity_id",
            table: "asset_tax_profiles",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_depreciation_schedules_asset_id",
            table: "depreciation_schedules",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_depreciation_schedules_book_id",
            table: "depreciation_schedules",
            column: "book_id");

        migrationBuilder.CreateIndex(
            name: "IX_depreciation_schedules_tenant_id_legal_entity_id",
            table: "depreciation_schedules",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_depreciation_schedules_tenant_id_legal_entity_id_asset_id_b~",
            table: "depreciation_schedules",
            columns: new[] { "tenant_id", "legal_entity_id", "asset_id", "book_id", "period_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "asset_book_policies");

        migrationBuilder.DropTable(
            name: "asset_life_reassessments");

        migrationBuilder.DropTable(
            name: "asset_tax_profiles");

        migrationBuilder.DropTable(
            name: "depreciation_schedules");

        migrationBuilder.DropTable(
            name: "asset_books");

        migrationBuilder.DropIndex(
            name: "IX_depreciation_runs_tenant_id_legal_entity_id_book_id_period_~",
            table: "depreciation_runs");

        migrationBuilder.DeleteData(
            table: "memberships",
            keyColumns: new[] { "legal_entity_id", "tenant_id", "user_id" },
            keyValues: new object[] { "LE-001", "T-001", "U-016" });

        migrationBuilder.DeleteData(
            table: "roles",
            keyColumn: "id",
            keyValue: "R-ASSETS2");

        migrationBuilder.DeleteData(
            table: "users",
            keyColumn: "id",
            keyValue: "U-016");

        migrationBuilder.DropColumn(
            name: "book_id",
            table: "depreciation_runs");

        migrationBuilder.DropSequence(
            name: "doc_abk");

        migrationBuilder.DropSequence(
            name: "doc_atp");

        migrationBuilder.DropSequence(
            name: "doc_drs");

        migrationBuilder.DropSequence(
            name: "doc_lra");

        migrationBuilder.UpdateData(
            table: "roles",
            keyColumn: "id",
            keyValue: "R-ASSETS",
            column: "permissions",
            value: new[] { "assets:read", "assets:write", "assets:approve", "projects:write", "projects:approve", "cases:write", "cases:read" });

        migrationBuilder.CreateIndex(
            name: "IX_depreciation_runs_tenant_id_legal_entity_id_period_id",
            table: "depreciation_runs",
            columns: new[] { "tenant_id", "legal_entity_id", "period_id" },
            unique: true);
    }
}
