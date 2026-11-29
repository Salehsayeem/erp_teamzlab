using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261129194254_AddAssetsDeepP2 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateSequence(
            name: "doc_aca");

        migrationBuilder.CreateSequence(
            name: "doc_acl");

        migrationBuilder.CreateSequence(
            name: "doc_acm");

        migrationBuilder.CreateSequence(
            name: "doc_acs");

        migrationBuilder.CreateSequence(
            name: "doc_atl");

        migrationBuilder.CreateSequence(
            name: "doc_ccm");

        migrationBuilder.CreateTable(
            name: "asset_capitalization_allocations",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                event_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                residual_rate = table.Column<decimal>(type: "numeric", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_capitalization_allocations", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_capitalization_allocations_fixed_assets_asset_id",
                    column: x => x.asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_capitalization_lines",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                event_id = table.Column<string>(type: "text", nullable: false),
                receipt_line_id = table.Column<string>(type: "text", nullable: false),
                included = table.Column<bool>(type: "boolean", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_capitalization_lines", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_capitalization_lines_fixed_assets_asset_id",
                    column: x => x.asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_components",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                parent_asset_id = table.Column<string>(type: "text", nullable: false),
                component_asset_id = table.Column<string>(type: "text", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_components", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_components_fixed_assets_component_asset_id",
                    column: x => x.component_asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_asset_components_fixed_assets_parent_asset_id",
                    column: x => x.parent_asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_count_campaigns",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                location_id = table.Column<string>(type: "text", nullable: true),
                snapshot_date = table.Column<DateOnly>(type: "date", nullable: false),
                population = table.Column<string>(type: "text", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                duplicate_scans = table.Column<int>(type: "integer", nullable: false),
                recon_json = table.Column<string>(type: "text", nullable: true),
                proposed_by = table.Column<string>(type: "text", nullable: true),
                proposed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_count_campaigns", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "asset_timeline_links",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                maintenance_event_id = table.Column<string>(type: "text", nullable: false),
                treatment = table.Column<int>(type: "integer", nullable: false),
                capitalization_event_id = table.Column<string>(type: "text", nullable: true),
                reason = table.Column<string>(type: "text", nullable: true),
                unlinked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                unlinked_by = table.Column<string>(type: "text", nullable: true),
                unlink_reason = table.Column<string>(type: "text", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_timeline_links", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_timeline_links_fixed_assets_asset_id",
                    column: x => x.asset_id,
                    principalTable: "fixed_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_count_scans",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                campaign_id = table.Column<string>(type: "text", nullable: false),
                asset_id = table.Column<string>(type: "text", nullable: false),
                counted_location_id = table.Column<string>(type: "text", nullable: true),
                note = table.Column<string>(type: "text", nullable: true),
                scanned_by = table.Column<string>(type: "text", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_count_scans", x => x.id);
                table.ForeignKey(
                    name: "FK_asset_count_scans_asset_count_campaigns_campaign_id",
                    column: x => x.campaign_id,
                    principalTable: "asset_count_campaigns",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_asset_capitalization_allocations_asset_id",
            table: "asset_capitalization_allocations",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_capitalization_allocations_event_id",
            table: "asset_capitalization_allocations",
            column: "event_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_capitalization_allocations_tenant_id_legal_entity_id",
            table: "asset_capitalization_allocations",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_capitalization_lines_asset_id",
            table: "asset_capitalization_lines",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_capitalization_lines_event_id",
            table: "asset_capitalization_lines",
            column: "event_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_capitalization_lines_tenant_id_legal_entity_id",
            table: "asset_capitalization_lines",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_capitalization_lines_tenant_id_legal_entity_id_receip~",
            table: "asset_capitalization_lines",
            columns: new[] { "tenant_id", "legal_entity_id", "receipt_line_id" },
            unique: true,
            filter: "included");

        migrationBuilder.CreateIndex(
            name: "IX_asset_components_component_asset_id",
            table: "asset_components",
            column: "component_asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_components_parent_asset_id",
            table: "asset_components",
            column: "parent_asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_components_tenant_id_legal_entity_id",
            table: "asset_components",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_components_tenant_id_legal_entity_id_parent_asset_id_~",
            table: "asset_components",
            columns: new[] { "tenant_id", "legal_entity_id", "parent_asset_id", "component_asset_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_asset_count_campaigns_tenant_id_legal_entity_id",
            table: "asset_count_campaigns",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_count_scans_campaign_id",
            table: "asset_count_scans",
            column: "campaign_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_count_scans_tenant_id_legal_entity_id",
            table: "asset_count_scans",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_asset_count_scans_tenant_id_legal_entity_id_campaign_id_ass~",
            table: "asset_count_scans",
            columns: new[] { "tenant_id", "legal_entity_id", "campaign_id", "asset_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_asset_timeline_links_asset_id",
            table: "asset_timeline_links",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_timeline_links_maintenance_event_id",
            table: "asset_timeline_links",
            column: "maintenance_event_id");

        migrationBuilder.CreateIndex(
            name: "IX_asset_timeline_links_tenant_id_legal_entity_id",
            table: "asset_timeline_links",
            columns: new[] { "tenant_id", "legal_entity_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "asset_capitalization_allocations");

        migrationBuilder.DropTable(
            name: "asset_capitalization_lines");

        migrationBuilder.DropTable(
            name: "asset_components");

        migrationBuilder.DropTable(
            name: "asset_count_scans");

        migrationBuilder.DropTable(
            name: "asset_timeline_links");

        migrationBuilder.DropTable(
            name: "asset_count_campaigns");

        migrationBuilder.DropSequence(
            name: "doc_aca");

        migrationBuilder.DropSequence(
            name: "doc_acl");

        migrationBuilder.DropSequence(
            name: "doc_acm");

        migrationBuilder.DropSequence(
            name: "doc_acs");

        migrationBuilder.DropSequence(
            name: "doc_atl");

        migrationBuilder.DropSequence(
            name: "doc_ccm");
    }
}
