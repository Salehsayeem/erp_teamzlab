using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261129143711_GrantJournalsReadRFin2 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.UpdateData(
            table: "roles",
            keyColumn: "id",
            keyValue: "R-FIN2",
            column: "permissions",
            value: new[] { "journals:read", "journals:write", "periods:read", "tax:read", "tax:write", "ap:read", "ap:write", "ar:write" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.UpdateData(
            table: "roles",
            keyColumn: "id",
            keyValue: "R-FIN2",
            column: "permissions",
            value: new[] { "journals:write", "periods:read", "tax:read", "tax:write", "ap:read", "ap:write", "ar:write" });
    }
}
