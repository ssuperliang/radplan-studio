using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddClinicalRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "object_revisions",
                schema: "patient",
                columns: table => new
                {
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_no = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    provenance_manifest_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    revision_token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    created_by_identity = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: false),
                    approved_by_identity = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: true),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approval_justification = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_object_revisions", x => x.revision_id);
                    table.ForeignKey(
                        name: "FK_object_revisions_clinical_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "patient",
                        principalTable: "clinical_objects",
                        principalColumn: "object_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "revision_provenance",
                schema: "patient",
                columns: table => new
                {
                    provenance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provenance_no = table.Column<int>(type: "integer", nullable: false),
                    entry_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    external_reference = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    referenced_revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    artifact_sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    detail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_revision_provenance", x => x.provenance_id);
                    table.ForeignKey(
                        name: "FK_revision_provenance_object_revisions_revision_id",
                        column: x => x.revision_id,
                        principalSchema: "patient",
                        principalTable: "object_revisions",
                        principalColumn: "revision_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_object_revisions_idempotency_key",
                schema: "patient",
                table: "object_revisions",
                column: "idempotency_key",
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_object_revisions_object_id_revision_no",
                schema: "patient",
                table: "object_revisions",
                columns: new[] { "object_id", "revision_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_object_revisions_object_id_status",
                schema: "patient",
                table: "object_revisions",
                columns: new[] { "object_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_revision_provenance_revision_id",
                schema: "patient",
                table: "revision_provenance",
                column: "revision_id");

            // Approved-revision immutability at the database level (ADR-007, T2.1.3): the service
            // state machine refuses invalid transitions, and the guard trigger rejects any direct
            // UPDATE or DELETE on an approved revision row - through any client, including raw SQL.
            migrationBuilder.Sql("""
                CREATE FUNCTION patient.reject_approved_revision_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD.status = 'Approved' THEN
                        RAISE EXCEPTION 'patient.object_revisions row % is approved and immutable: % rejected',
                            OLD.revision_id, TG_OP;
                    END IF;
                    RETURN COALESCE(NEW, OLD);
                END;
                $$;

                CREATE TRIGGER object_revisions_approved_immutable
                    BEFORE UPDATE OR DELETE ON patient.object_revisions
                    FOR EACH ROW EXECUTE FUNCTION patient.reject_approved_revision_mutation();
                """);

            // Provenance is append-only from creation (ADR-007): entries are never rewritten, not
            // even for drafts; the manifest hash binds them to the revision.
            migrationBuilder.Sql("""
                CREATE FUNCTION patient.reject_provenance_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'patient.revision_provenance is append-only: % on provenance % is rejected',
                        TG_OP, OLD.provenance_id;
                END;
                $$;

                CREATE TRIGGER revision_provenance_append_only
                    BEFORE UPDATE OR DELETE ON patient.revision_provenance
                    FOR EACH ROW EXECUTE FUNCTION patient.reject_provenance_mutation();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS object_revisions_approved_immutable ON patient.object_revisions; " +
                "DROP FUNCTION IF EXISTS patient.reject_approved_revision_mutation(); " +
                "DROP TRIGGER IF EXISTS revision_provenance_append_only ON patient.revision_provenance; " +
                "DROP FUNCTION IF EXISTS patient.reject_provenance_mutation();");

            migrationBuilder.DropTable(
                name: "revision_provenance",
                schema: "patient");

            migrationBuilder.DropTable(
                name: "object_revisions",
                schema: "patient");
        }
    }
}
