using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261129070820_AddPoCurrencyQF3 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "currency",
            table: "purchase_orders",
            type: "text",
            nullable: false,
            // Q-F3 (ratified): default BDT — existing rows backfill to the demo entity's currency
            defaultValue: "BDT");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "currency",
            table: "purchase_orders");
    }
}
