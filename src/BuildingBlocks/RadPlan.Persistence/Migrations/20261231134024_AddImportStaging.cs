using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddImportStaging : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "import_batches",
                schema: "imaging",
                columns: table => new
                {
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    source_label = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    publish_idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by_identity = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_batches", x => x.batch_id);
                });

            migrationBuilder.CreateTable(
                name: "staged_instances",
                schema: "imaging",
                columns: table => new
                {
                    staged_instance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    source_location = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    study_instance_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    series_instance_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    sop_instance_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    sop_class_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    modality = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    transfer_syntax_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    frame_of_reference_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    patient_identifier = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    patient_identifier_issuer = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, defaultValue: ""),
                    patient_name = table.Column<string>(type: "character varying(192)", maxLength: 192, nullable: true),
                    patient_birth_date = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    patient_sex = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    instance_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    referenced_sop_instance_uids = table.Column<List<string>>(type: "text[]", nullable: false),
                    byte_length = table.Column<long>(type: "bigint", nullable: false),
                    checksum_sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    object_state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    matched_patient_id = table.Column<Guid>(type: "uuid", nullable: true),
                    diagnostics = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_staged_instances", x => x.staged_instance_id);
                    table.ForeignKey(
                        name: "FK_staged_instances_import_batches_batch_id",
                        column: x => x.batch_id,
                        principalSchema: "imaging",
                        principalTable: "import_batches",
                        principalColumn: "batch_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_import_batches_publish_idempotency_key",
                schema: "imaging",
                table: "import_batches",
                column: "publish_idempotency_key",
                unique: true,
                filter: "publish_idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_import_batches_status",
                schema: "imaging",
                table: "import_batches",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "IX_staged_instances_batch_id_object_state",
                schema: "imaging",
                table: "staged_instances",
                columns: new[] { "batch_id", "object_state" });

            migrationBuilder.CreateIndex(
                name: "IX_staged_instances_batch_id_sop_instance_uid_checksum_sha256",
                schema: "imaging",
                table: "staged_instances",
                columns: new[] { "batch_id", "sop_instance_uid", "checksum_sha256" },
                unique: true,
                filter: "sop_instance_uid IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_staged_instances_sop_instance_uid",
                schema: "imaging",
                table: "staged_instances",
                column: "sop_instance_uid");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "staged_instances",
                schema: "imaging");

            migrationBuilder.DropTable(
                name: "import_batches",
                schema: "imaging");
        }
    }
}
