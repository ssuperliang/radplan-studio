using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboundTransferJournal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "outbound_transfers",
                schema: "imaging",
                columns: table => new
                {
                    transfer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    destination_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    destination_label = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    payload_refs = table.Column<string>(type: "text", nullable: false),
                    staged_batch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    max_attempts = table.Column<int>(type: "integer", nullable: false),
                    receipt = table.Column<string>(type: "text", nullable: true),
                    last_error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    last_error_message = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    last_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by_identity = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbound_transfers", x => x.transfer_id);
                    table.CheckConstraint("ck_outbound_transfers_state", "state IN ('Pending','InFlight','Delivered','Failed','NeedsReconciliation')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_outbound_transfers_destination_kind_destination_label_idemp~",
                schema: "imaging",
                table: "outbound_transfers",
                columns: new[] { "destination_kind", "destination_label", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_outbound_transfers_state",
                schema: "imaging",
                table: "outbound_transfers",
                column: "state");

            migrationBuilder.CreateIndex(
                name: "IX_outbound_transfers_updated_at",
                schema: "imaging",
                table: "outbound_transfers",
                column: "updated_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outbound_transfers",
                schema: "imaging");
        }
    }
}
