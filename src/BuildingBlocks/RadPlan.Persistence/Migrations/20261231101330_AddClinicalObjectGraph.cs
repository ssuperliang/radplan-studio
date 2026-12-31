using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddClinicalObjectGraph : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "clinical_objects",
                schema: "patient",
                columns: table => new
                {
                    object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    logical_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    dicom_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinical_objects", x => x.object_id);
                    table.ForeignKey(
                        name: "FK_clinical_objects_patients_patient_id",
                        column: x => x.patient_id,
                        principalSchema: "patient",
                        principalTable: "patients",
                        principalColumn: "patient_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "object_references",
                schema: "patient",
                columns: table => new
                {
                    reference_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    relation_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    validation_state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_by_identity = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_object_references", x => x.reference_id);
                    table.ForeignKey(
                        name: "FK_object_references_clinical_objects_source_object_id",
                        column: x => x.source_object_id,
                        principalSchema: "patient",
                        principalTable: "clinical_objects",
                        principalColumn: "object_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_clinical_objects_kind_dicom_uid",
                schema: "patient",
                table: "clinical_objects",
                columns: new[] { "kind", "dicom_uid" },
                unique: true,
                filter: "dicom_uid IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_clinical_objects_patient_id",
                schema: "patient",
                table: "clinical_objects",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "IX_object_references_source_object_id_target_object_id_relatio~",
                schema: "patient",
                table: "object_references",
                columns: new[] { "source_object_id", "target_object_id", "relation_type" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_object_references_target_object_id",
                schema: "patient",
                table: "object_references",
                column: "target_object_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "object_references",
                schema: "patient");

            migrationBuilder.DropTable(
                name: "clinical_objects",
                schema: "patient");
        }
    }
}
