using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialPlatformSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "platform");

            // Module schemas are provisioned empty; each owning feature adds its own tables via
            // additive migrations (architecture §19.3, docs/architecture/persistence.md).
            migrationBuilder.EnsureSchema(name: "patient");
            migrationBuilder.EnsureSchema(name: "imaging");
            migrationBuilder.EnsureSchema(name: "structures");
            migrationBuilder.EnsureSchema(name: "planning");
            migrationBuilder.EnsureSchema(name: "dose");
            migrationBuilder.EnsureSchema(name: "approval");
            migrationBuilder.EnsureSchema(name: "interoperability");
            migrationBuilder.EnsureSchema(name: "workspace");

            migrationBuilder.CreateTable(
                name: "schema_versions",
                schema: "platform",
                columns: table => new
                {
                    schema = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    migration = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_schema_versions", x => x.schema);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "schema_versions",
                schema: "platform");

            migrationBuilder.DropSchema(name: "workspace");
            migrationBuilder.DropSchema(name: "interoperability");
            migrationBuilder.DropSchema(name: "approval");
            migrationBuilder.DropSchema(name: "dose");
            migrationBuilder.DropSchema(name: "planning");
            migrationBuilder.DropSchema(name: "structures");
            migrationBuilder.DropSchema(name: "imaging");
            migrationBuilder.DropSchema(name: "patient");
            migrationBuilder.DropSchema(name: "platform");
        }
    }
}
