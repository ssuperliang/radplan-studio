using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspaceSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "workspace");

            migrationBuilder.CreateTable(
                name: "workspace_snapshots",
                schema: "workspace",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_subject = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_version = table.Column<int>(type: "integer", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    state_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state_json = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workspace_snapshots", x => x.workspace_id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_workspace_snapshots_owner_subject_patient_id",
                schema: "workspace",
                table: "workspace_snapshots",
                columns: new[] { "owner_subject", "patient_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_workspace_snapshots_owner_subject_updated_at",
                schema: "workspace",
                table: "workspace_snapshots",
                columns: new[] { "owner_subject", "updated_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "workspace_snapshots",
                schema: "workspace");
        }
    }
}
