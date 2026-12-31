using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "audit");

            migrationBuilder.CreateTable(
                name: "audit_events",
                schema: "audit",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_identity = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: false),
                    actor_role = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    action = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    target_object_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    target_revision = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    outcome = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    justification = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    trace_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    payload_digest = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    previous_event_digest = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    event_digest = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_events", x => x.sequence);
                });

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_action",
                schema: "audit",
                table: "audit_events",
                column: "action");

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_timestamp",
                schema: "audit",
                table: "audit_events",
                column: "timestamp");

            // Append-only enforcement at the database level (T1.5.3): the application exposes no
            // update/delete path, and the guard trigger rejects any direct UPDATE or DELETE on the
            // trail. Integrity checks that must exercise tamper detection run as the table owner
            // with the trigger disabled explicitly (audited operationally), then re-enable it.
            migrationBuilder.Sql("""
                CREATE FUNCTION audit.reject_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'audit.audit_events is append-only: % on sequence % is rejected',
                        TG_OP, COALESCE(OLD.sequence::text, 'n/a');
                END;
                $$;

                CREATE TRIGGER audit_events_append_only
                    BEFORE UPDATE OR DELETE ON audit.audit_events
                    FOR EACH ROW EXECUTE FUNCTION audit.reject_mutation();

                -- One-row chain state (head digest + event count), updated transactionally by the
                -- append path. Makes deletion of any event row - including the head - detectable.
                -- The table is intentionally mutable; tampering with it is detectable by
                -- verification recomputation (external anchoring remains a release gate).
                CREATE TABLE audit.audit_chain_state (
                    id text PRIMARY KEY,
                    head_digest character(64) NOT NULL,
                    event_count bigint NOT NULL,
                    updated_at timestamp with time zone NOT NULL
                );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS audit_events_append_only ON audit.audit_events; " +
                "DROP TABLE IF EXISTS audit.audit_chain_state; " +
                "DROP FUNCTION IF EXISTS audit.reject_mutation();");

            migrationBuilder.DropTable(
                name: "audit_events",
                schema: "audit");
        }
    }
}
