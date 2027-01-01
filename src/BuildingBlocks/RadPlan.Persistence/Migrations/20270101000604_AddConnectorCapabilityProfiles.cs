using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddConnectorCapabilityProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "connector_capability_profiles",
                schema: "imaging",
                columns: table => new
                {
                    profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    source_label = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    sdk_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    adapter_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    adapter_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    supports_query = table.Column<bool>(type: "boolean", nullable: false),
                    supports_retrieve = table.Column<bool>(type: "boolean", nullable: false),
                    supports_store = table.Column<bool>(type: "boolean", nullable: false),
                    supports_push = table.Column<bool>(type: "boolean", nullable: false),
                    supported_sop_classes = table.Column<string>(type: "text", nullable: false),
                    supported_transfer_syntaxes = table.Column<string>(type: "text", nullable: false),
                    protocols = table.Column<string>(type: "text", nullable: false),
                    pinned = table.Column<bool>(type: "boolean", nullable: false),
                    recorded_by_identity = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_connector_capability_profiles", x => x.profile_id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_connector_capability_profiles_source_kind_source_label",
                schema: "imaging",
                table: "connector_capability_profiles",
                columns: new[] { "source_kind", "source_label" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_connector_capability_profiles_updated_at",
                schema: "imaging",
                table: "connector_capability_profiles",
                column: "updated_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "connector_capability_profiles",
                schema: "imaging");
        }
    }
}
