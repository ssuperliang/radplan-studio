using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspaceSnapshotContextSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_workspace_snapshots_owner_subject_patient_id",
                schema: "workspace",
                table: "workspace_snapshots");

            migrationBuilder.AddColumn<string>(
                name: "context_kind",
                schema: "workspace",
                table: "workspace_snapshots",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "patient");

            migrationBuilder.AddColumn<Guid>(
                name: "course_id",
                schema: "workspace",
                table: "workspace_snapshots",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "state_schema_version",
                schema: "workspace",
                table: "workspace_snapshots",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "1.0.0");

            migrationBuilder.CreateIndex(
                name: "ux_workspace_snapshots_owner_course",
                schema: "workspace",
                table: "workspace_snapshots",
                columns: new[] { "owner_subject", "course_id" },
                unique: true,
                filter: "context_kind = 'course'");

            migrationBuilder.CreateIndex(
                name: "ux_workspace_snapshots_owner_patient",
                schema: "workspace",
                table: "workspace_snapshots",
                columns: new[] { "owner_subject", "patient_id" },
                unique: true,
                filter: "context_kind = 'patient'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_workspace_snapshots_owner_course",
                schema: "workspace",
                table: "workspace_snapshots");

            migrationBuilder.DropIndex(
                name: "ux_workspace_snapshots_owner_patient",
                schema: "workspace",
                table: "workspace_snapshots");

            migrationBuilder.DropColumn(
                name: "context_kind",
                schema: "workspace",
                table: "workspace_snapshots");

            migrationBuilder.DropColumn(
                name: "course_id",
                schema: "workspace",
                table: "workspace_snapshots");

            migrationBuilder.DropColumn(
                name: "state_schema_version",
                schema: "workspace",
                table: "workspace_snapshots");

            migrationBuilder.CreateIndex(
                name: "IX_workspace_snapshots_owner_subject_patient_id",
                schema: "workspace",
                table: "workspace_snapshots",
                columns: new[] { "owner_subject", "patient_id" },
                unique: true);
        }
    }
}
