using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Migrations;

/// <inheritdoc />
public partial class _20261130094850_AddAssetsDeepP4 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateSequence(
            name: "doc_pac");

        migrationBuilder.CreateSequence(
            name: "doc_pas");

        migrationBuilder.CreateSequence(
            name: "doc_pbs");

        migrationBuilder.CreateSequence(
            name: "doc_pcmt");

        migrationBuilder.CreateSequence(
            name: "doc_pcr");

        migrationBuilder.CreateSequence(
            name: "doc_pex");

        migrationBuilder.CreateSequence(
            name: "doc_pjbl");

        migrationBuilder.CreateSequence(
            name: "doc_pte");

        migrationBuilder.CreateSequence(
            name: "doc_pts");

        migrationBuilder.CreateSequence(
            name: "doc_pwg");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "closed_at",
            table: "projects",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "closed_by",
            table: "projects",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "closure_waiver_by",
            table: "projects",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "closure_waiver_expires_at",
            table: "projects",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "closure_waiver_reason",
            table: "projects",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "reopen_reason",
            table: "projects",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "reopened_at",
            table: "projects",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "reopened_by",
            table: "projects",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "wbs_group_id",
            table: "project_tasks",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "project_actuals",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                source_key = table.Column<string>(type: "text", nullable: false),
                category = table.Column<string>(type: "text", nullable: false),
                period_id = table.Column<string>(type: "text", nullable: false),
                accounting_date = table.Column<DateOnly>(type: "date", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                reversal_of_id = table.Column<string>(type: "text", nullable: true),
                status = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_actuals", x => x.id);
                table.ForeignKey(
                    name: "FK_project_actuals_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_assignments",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                worker_id = table.Column<string>(type: "text", nullable: true),
                role_demand = table.Column<string>(type: "text", nullable: true),
                capacity_percent = table.Column<decimal>(type: "numeric", nullable: false),
                from_date = table.Column<DateOnly>(type: "date", nullable: false),
                to_date = table.Column<DateOnly>(type: "date", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_assignments", x => x.id);
                table.ForeignKey(
                    name: "FK_project_assignments_employments_worker_id",
                    column: x => x.worker_id,
                    principalTable: "employments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_project_assignments_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_baselines",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                effective_date = table.Column<DateOnly>(type: "date", nullable: false),
                budget_amount = table.Column<decimal>(type: "numeric", nullable: false),
                finish_date = table.Column<DateOnly>(type: "date", nullable: true),
                scope_note = table.Column<string>(type: "text", nullable: true),
                status = table.Column<int>(type: "integer", nullable: false),
                proposed_by = table.Column<string>(type: "text", nullable: false),
                proposed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_baselines", x => x.id);
                table.ForeignKey(
                    name: "FK_project_baselines_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_budget_lines",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                category = table.Column<string>(type: "text", nullable: false),
                period_id = table.Column<string>(type: "text", nullable: false),
                period_start = table.Column<DateOnly>(type: "date", nullable: false),
                period_end = table.Column<DateOnly>(type: "date", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric", nullable: false),
                consumed_actuals = table.Column<decimal>(type: "numeric", nullable: false),
                consumed_commitments = table.Column<decimal>(type: "numeric", nullable: false),
                over_limit_policy = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_budget_lines", x => x.id);
                table.ForeignKey(
                    name: "FK_project_budget_lines_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_change_requests",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                title = table.Column<string>(type: "text", nullable: false),
                scope_impact = table.Column<string>(type: "text", nullable: true),
                budget_impact = table.Column<decimal>(type: "numeric", nullable: false),
                requested_effective_date = table.Column<DateOnly>(type: "date", nullable: true),
                effective_date = table.Column<DateOnly>(type: "date", nullable: true),
                status = table.Column<int>(type: "integer", nullable: false),
                rejection_rationale = table.Column<string>(type: "text", nullable: true),
                proposed_by = table.Column<string>(type: "text", nullable: false),
                proposed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_change_requests", x => x.id);
                table.ForeignKey(
                    name: "FK_project_change_requests_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_commitments",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                source_system_id = table.Column<string>(type: "text", nullable: false),
                source_version = table.Column<int>(type: "integer", nullable: false),
                source_type = table.Column<string>(type: "text", nullable: false),
                category = table.Column<string>(type: "text", nullable: false),
                period_id = table.Column<string>(type: "text", nullable: false),
                open_amount = table.Column<decimal>(type: "numeric", nullable: false),
                prior_amount = table.Column<decimal>(type: "numeric", nullable: false),
                prior_version = table.Column<int>(type: "integer", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_commitments", x => x.id);
                table.ForeignKey(
                    name: "FK_project_commitments_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_expenses",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                category = table.Column<string>(type: "text", nullable: false),
                expense_date = table.Column<DateOnly>(type: "date", nullable: false),
                original_amount = table.Column<decimal>(type: "numeric", nullable: false),
                currency = table.Column<string>(type: "text", nullable: false),
                functional_amount = table.Column<decimal>(type: "numeric", nullable: false),
                functional_currency = table.Column<string>(type: "text", nullable: false),
                fx_rate_ref = table.Column<string>(type: "text", nullable: true),
                fx_rate_date = table.Column<DateOnly>(type: "date", nullable: true),
                reimbursable = table.Column<bool>(type: "boolean", nullable: false),
                billable = table.Column<bool>(type: "boolean", nullable: false),
                attachment_ref = table.Column<string>(type: "text", nullable: true),
                waiver_reason = table.Column<string>(type: "text", nullable: true),
                waived_by = table.Column<string>(type: "text", nullable: true),
                waived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_expenses", x => x.id);
                table.ForeignKey(
                    name: "FK_project_expenses_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_timesheets",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                worker_id = table.Column<string>(type: "text", nullable: false),
                period_start = table.Column<DateOnly>(type: "date", nullable: false),
                period_end = table.Column<DateOnly>(type: "date", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                submitted_by = table.Column<string>(type: "text", nullable: true),
                submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                approved_by = table.Column<string>(type: "text", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                returned_by = table.Column<string>(type: "text", nullable: true),
                returned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                return_reason = table.Column<string>(type: "text", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_timesheets", x => x.id);
                table.ForeignKey(
                    name: "FK_project_timesheets_employments_worker_id",
                    column: x => x.worker_id,
                    principalTable: "employments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_project_timesheets_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_wbs_groups",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                budget_amount = table.Column<decimal>(type: "numeric", nullable: false),
                status = table.Column<int>(type: "integer", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_wbs_groups", x => x.id);
                table.ForeignKey(
                    name: "FK_project_wbs_groups_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "project_time_entries",
            columns: table => new
            {
                id = table.Column<string>(type: "text", nullable: false),
                tenant_id = table.Column<string>(type: "text", nullable: false),
                legal_entity_id = table.Column<string>(type: "text", nullable: false),
                project_id = table.Column<string>(type: "text", nullable: false),
                task_id = table.Column<string>(type: "text", nullable: true),
                worker_id = table.Column<string>(type: "text", nullable: false),
                work_date = table.Column<DateOnly>(type: "date", nullable: false),
                entered_hours = table.Column<decimal>(type: "numeric", nullable: false),
                approved_hours = table.Column<decimal>(type: "numeric", nullable: true),
                timesheet_id = table.Column<string>(type: "text", nullable: true),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_project_time_entries", x => x.id);
                table.ForeignKey(
                    name: "FK_project_time_entries_employments_worker_id",
                    column: x => x.worker_id,
                    principalTable: "employments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_project_time_entries_project_timesheets_timesheet_id",
                    column: x => x.timesheet_id,
                    principalTable: "project_timesheets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_project_time_entries_projects_project_id",
                    column: x => x.project_id,
                    principalTable: "projects",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_project_tasks_wbs_group_id",
            table: "project_tasks",
            column: "wbs_group_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_actuals_project_id",
            table: "project_actuals",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_actuals_reversal_of_id",
            table: "project_actuals",
            column: "reversal_of_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_actuals_tenant_id_legal_entity_id_project_id_source~",
            table: "project_actuals",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id", "source_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_project_assignments_project_id",
            table: "project_assignments",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_assignments_tenant_id_legal_entity_id",
            table: "project_assignments",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_project_assignments_worker_id",
            table: "project_assignments",
            column: "worker_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_baselines_project_id",
            table: "project_baselines",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_baselines_tenant_id_legal_entity_id_project_id_vers~",
            table: "project_baselines",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id", "version" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_project_budget_lines_project_id",
            table: "project_budget_lines",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_budget_lines_tenant_id_legal_entity_id_project_id_c~",
            table: "project_budget_lines",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id", "category", "period_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_project_change_requests_project_id",
            table: "project_change_requests",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_change_requests_tenant_id_legal_entity_id",
            table: "project_change_requests",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_project_commitments_project_id",
            table: "project_commitments",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_commitments_tenant_id_legal_entity_id_project_id_so~",
            table: "project_commitments",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id", "source_system_id", "source_version" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_project_expenses_project_id",
            table: "project_expenses",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_expenses_tenant_id_legal_entity_id",
            table: "project_expenses",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_project_time_entries_project_id",
            table: "project_time_entries",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_time_entries_tenant_id_legal_entity_id",
            table: "project_time_entries",
            columns: new[] { "tenant_id", "legal_entity_id" });

        migrationBuilder.CreateIndex(
            name: "IX_project_time_entries_timesheet_id",
            table: "project_time_entries",
            column: "timesheet_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_time_entries_worker_id",
            table: "project_time_entries",
            column: "worker_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_timesheets_project_id",
            table: "project_timesheets",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_timesheets_tenant_id_legal_entity_id_project_id_wor~",
            table: "project_timesheets",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id", "worker_id", "period_start" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_project_timesheets_worker_id",
            table: "project_timesheets",
            column: "worker_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_wbs_groups_project_id",
            table: "project_wbs_groups",
            column: "project_id");

        migrationBuilder.CreateIndex(
            name: "IX_project_wbs_groups_tenant_id_legal_entity_id_project_id_code",
            table: "project_wbs_groups",
            columns: new[] { "tenant_id", "legal_entity_id", "project_id", "code" },
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_project_tasks_project_wbs_groups_wbs_group_id",
            table: "project_tasks",
            column: "wbs_group_id",
            principalTable: "project_wbs_groups",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_project_tasks_project_wbs_groups_wbs_group_id",
            table: "project_tasks");

        migrationBuilder.DropTable(
            name: "project_actuals");

        migrationBuilder.DropTable(
            name: "project_assignments");

        migrationBuilder.DropTable(
            name: "project_baselines");

        migrationBuilder.DropTable(
            name: "project_budget_lines");

        migrationBuilder.DropTable(
            name: "project_change_requests");

        migrationBuilder.DropTable(
            name: "project_commitments");

        migrationBuilder.DropTable(
            name: "project_expenses");

        migrationBuilder.DropTable(
            name: "project_time_entries");

        migrationBuilder.DropTable(
            name: "project_wbs_groups");

        migrationBuilder.DropTable(
            name: "project_timesheets");

        migrationBuilder.DropIndex(
            name: "IX_project_tasks_wbs_group_id",
            table: "project_tasks");

        migrationBuilder.DropColumn(
            name: "closed_at",
            table: "projects");

        migrationBuilder.DropColumn(
            name: "closed_by",
            table: "projects");

        migrationBuilder.DropColumn(
            name: "closure_waiver_by",
            table: "projects");

        migrationBuilder.DropColumn(
            name: "closure_waiver_expires_at",
            table: "projects");

        migrationBuilder.DropColumn(
            name: "closure_waiver_reason",
            table: "projects");

        migrationBuilder.DropColumn(
            name: "reopen_reason",
            table: "projects");

        migrationBuilder.DropColumn(
            name: "reopened_at",
            table: "projects");

        migrationBuilder.DropColumn(
            name: "reopened_by",
            table: "projects");

        migrationBuilder.DropColumn(
            name: "wbs_group_id",
            table: "project_tasks");

        migrationBuilder.DropSequence(
            name: "doc_pac");

        migrationBuilder.DropSequence(
            name: "doc_pas");

        migrationBuilder.DropSequence(
            name: "doc_pbs");

        migrationBuilder.DropSequence(
            name: "doc_pcmt");

        migrationBuilder.DropSequence(
            name: "doc_pcr");

        migrationBuilder.DropSequence(
            name: "doc_pex");

        migrationBuilder.DropSequence(
            name: "doc_pjbl");

        migrationBuilder.DropSequence(
            name: "doc_pte");

        migrationBuilder.DropSequence(
            name: "doc_pts");

        migrationBuilder.DropSequence(
            name: "doc_pwg");
    }
}
