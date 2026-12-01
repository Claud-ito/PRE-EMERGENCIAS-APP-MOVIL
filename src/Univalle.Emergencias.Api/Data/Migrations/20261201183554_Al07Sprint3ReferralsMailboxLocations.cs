using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Univalle.Emergencias.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Al07Sprint3ReferralsMailboxLocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Number",
                table: "IncidentFinalReports",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "LiveLocations",
                columns: table => new
                {
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Latitude = table.Column<double>(type: "float", nullable: false),
                    Longitude = table.Column<double>(type: "float", nullable: false),
                    AccuracyMeters = table.Column<double>(type: "float", nullable: true),
                    CapturedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReceivedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ConsentedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    StoppedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    StopReason = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LiveLocations", x => new { x.IncidentId, x.UserId });
                    table.ForeignKey(
                        name: "FK_LiveLocations_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "IncidentId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LiveLocations_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LocationTrackingSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    StaleAfterMinutes = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationTrackingSettings", x => x.Id);
                    table.CheckConstraint("CK_LocationTrackingSettings_StaleAfterMinutes", "[StaleAfterMinutes] BETWEEN 1 AND 60");
                });

            migrationBuilder.CreateTable(
                name: "MedicalReferrals",
                columns: table => new
                {
                    ReferralId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InjuryRecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CenterName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Responsible = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    CenterPhone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ContactedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CalledByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MedicalReferrals", x => x.ReferralId);
                    table.ForeignKey(
                        name: "FK_MedicalReferrals_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "IncidentId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MedicalReferrals_InjuryRecords_InjuryRecordId",
                        column: x => x.InjuryRecordId,
                        principalTable: "InjuryRecords",
                        principalColumn: "InjuryRecordId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MedicalReferrals_Users_CalledByUserId",
                        column: x => x.CalledByUserId,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SuggestionMailboxClosures",
                columns: table => new
                {
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClosedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ClosedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SuggestionMailboxClosures", x => x.IncidentId);
                    table.ForeignKey(
                        name: "FK_SuggestionMailboxClosures_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "IncidentId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SuggestionMailboxClosures_Users_ClosedByUserId",
                        column: x => x.ClosedByUserId,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            // Los informes que ya existían reciben un número correlativo por fecha de creación
            // antes de exigir que el número sea único.
            migrationBuilder.Sql(@"
WITH Ordered AS (
    SELECT Number, ROW_NUMBER() OVER (ORDER BY CreatedAtUtc, ReportId) AS Seq
    FROM IncidentFinalReports
)
UPDATE Ordered SET Number = Seq;");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentFinalReports_Number",
                table: "IncidentFinalReports",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LiveLocations_UserId",
                table: "LiveLocations",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_MedicalReferrals_CalledByUserId",
                table: "MedicalReferrals",
                column: "CalledByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_MedicalReferrals_IncidentId_InjuryRecordId_ContactedAtUtc",
                table: "MedicalReferrals",
                columns: new[] { "IncidentId", "InjuryRecordId", "ContactedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MedicalReferrals_InjuryRecordId",
                table: "MedicalReferrals",
                column: "InjuryRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_SuggestionMailboxClosures_ClosedByUserId",
                table: "SuggestionMailboxClosures",
                column: "ClosedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LiveLocations");

            migrationBuilder.DropTable(
                name: "LocationTrackingSettings");

            migrationBuilder.DropTable(
                name: "MedicalReferrals");

            migrationBuilder.DropTable(
                name: "SuggestionMailboxClosures");

            migrationBuilder.DropIndex(
                name: "IX_IncidentFinalReports_Number",
                table: "IncidentFinalReports");

            migrationBuilder.DropColumn(
                name: "Number",
                table: "IncidentFinalReports");
        }
    }
}
