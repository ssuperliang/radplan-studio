using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspaceCommandJournal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "command_journal",
                schema: "workspace",
                columns: table => new
                {
                    command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_subject = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: false),
                    actor_identity = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    command_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    request_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    expected_revision_token = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    resulting_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    resulting_revision_token = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    resulting_revision_no = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    committed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_command_journal", x => x.command_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_command_journal_owner_patient_time",
                schema: "workspace",
                table: "command_journal",
                columns: new[] { "owner_subject", "patient_id", "committed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_command_journal_patient_object",
                schema: "workspace",
                table: "command_journal",
                columns: new[] { "patient_id", "object_id" });

            migrationBuilder.CreateIndex(
                name: "ux_command_journal_owner_key",
                schema: "workspace",
                table: "command_journal",
                columns: new[] { "owner_subject", "idempotency_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "command_journal",
                schema: "workspace");
        }
    }
}
