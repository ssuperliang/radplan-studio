using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RadPlan.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPatientIdentityAndCourses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "patient");

            migrationBuilder.EnsureSchema(
                name: "imaging");

            migrationBuilder.CreateTable(
                name: "patient_identity_conflicts",
                schema: "patient",
                columns: table => new
                {
                    conflict_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issuer = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    identifier = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    existing_patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    incoming_patient_id = table.Column<Guid>(type: "uuid", nullable: true),
                    incoming_detail = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    resolved_patient_id = table.Column<Guid>(type: "uuid", nullable: true),
                    resolved_by = table.Column<string>(type: "character varying(768)", maxLength: 768, nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolution_note = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_patient_identity_conflicts", x => x.conflict_id);
                });

            migrationBuilder.CreateTable(
                name: "patients",
                schema: "patient",
                columns: table => new
                {
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    merged_into_patient_id = table.Column<Guid>(type: "uuid", nullable: true),
                    display_label = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_patients", x => x.patient_id);
                });

            migrationBuilder.CreateTable(
                name: "studies",
                schema: "imaging",
                columns: table => new
                {
                    study_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    study_instance_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    study_date = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studies", x => x.study_id);
                });

            migrationBuilder.CreateTable(
                name: "courses",
                schema: "patient",
                columns: table => new
                {
                    course_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    label = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    intent = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_courses", x => x.course_id);
                    table.ForeignKey(
                        name: "FK_courses_patients_patient_id",
                        column: x => x.patient_id,
                        principalSchema: "patient",
                        principalTable: "patients",
                        principalColumn: "patient_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "patient_identifiers",
                schema: "patient",
                columns: table => new
                {
                    identifier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issuer = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    identifier = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_patient_identifiers", x => x.identifier_id);
                    table.ForeignKey(
                        name: "FK_patient_identifiers_patients_patient_id",
                        column: x => x.patient_id,
                        principalSchema: "patient",
                        principalTable: "patients",
                        principalColumn: "patient_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "series",
                schema: "imaging",
                columns: table => new
                {
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    study_id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_instance_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    modality = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    frame_of_reference_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_series", x => x.series_id);
                    table.ForeignKey(
                        name: "FK_series_studies_study_id",
                        column: x => x.study_id,
                        principalSchema: "imaging",
                        principalTable: "studies",
                        principalColumn: "study_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_courses_patient_id_label",
                schema: "patient",
                table: "courses",
                columns: new[] { "patient_id", "label" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_patient_identifiers_issuer_identifier",
                schema: "patient",
                table: "patient_identifiers",
                columns: new[] { "issuer", "identifier" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_patient_identifiers_patient_id",
                schema: "patient",
                table: "patient_identifiers",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "IX_patient_identity_conflicts_issuer_identifier_status",
                schema: "patient",
                table: "patient_identity_conflicts",
                columns: new[] { "issuer", "identifier", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_series_series_instance_uid",
                schema: "imaging",
                table: "series",
                column: "series_instance_uid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_series_study_id",
                schema: "imaging",
                table: "series",
                column: "study_id");

            migrationBuilder.CreateIndex(
                name: "IX_studies_patient_id",
                schema: "imaging",
                table: "studies",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "IX_studies_study_instance_uid",
                schema: "imaging",
                table: "studies",
                column: "study_instance_uid",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "courses",
                schema: "patient");

            migrationBuilder.DropTable(
                name: "patient_identifiers",
                schema: "patient");

            migrationBuilder.DropTable(
                name: "patient_identity_conflicts",
                schema: "patient");

            migrationBuilder.DropTable(
                name: "series",
                schema: "imaging");

            migrationBuilder.DropTable(
                name: "patients",
                schema: "patient");

            migrationBuilder.DropTable(
                name: "studies",
                schema: "imaging");
        }
    }
}
