using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRevisionDependencies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "object_dependencies",
                schema: "patient",
                columns: table => new
                {
                    dependency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dependent_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    upstream_object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    upstream_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    expected_content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    stale_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    invalidated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    invalidated_by_revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_object_dependencies", x => x.dependency_id);
                    table.ForeignKey(
                        name: "FK_object_dependencies_object_revisions_dependent_revision_id",
                        column: x => x.dependent_revision_id,
                        principalSchema: "patient",
                        principalTable: "object_revisions",
                        principalColumn: "revision_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_object_dependencies_dependent_revision_id_kind_upstream_obj~",
                schema: "patient",
                table: "object_dependencies",
                columns: new[] { "dependent_revision_id", "kind", "upstream_object_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_object_dependencies_upstream_object_id_status",
                schema: "patient",
                table: "object_dependencies",
                columns: new[] { "upstream_object_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_object_dependencies_upstream_revision_id",
                schema: "patient",
                table: "object_dependencies",
                column: "upstream_revision_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "object_dependencies",
                schema: "patient");
        }
    }
}
