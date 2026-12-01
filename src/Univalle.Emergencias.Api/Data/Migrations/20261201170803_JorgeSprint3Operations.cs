using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Univalle.Emergencias.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class JorgeSprint3Operations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Message",
                table: "NotificationEntries",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ModuleId",
                table: "NotificationEntries",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ClosedByUserId",
                table: "Incidents",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "MailboxClosedAtUtc",
                table: "Incidents",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "MembersNotifiedAtUtc",
                table: "Callouts",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OperationalEntries",
                columns: table => new
                {
                    RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    Severity = table.Column<int>(type: "int", nullable: true),
                    Text = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    RecipientId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CalledAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OperationalEntries", x => x.RequestId);
                    table.ForeignKey(
                        name: "FK_OperationalEntries_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "IncidentId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ResponderProfiles",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Specialty = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResponderProfiles", x => x.UserId);
                });

            // V5 permitted multiple current teams. An ambiguous roster needs an institutional decision.
            migrationBuilder.Sql("""
                IF EXISTS (SELECT UserId FROM BrigadeMembers GROUP BY UserId HAVING COUNT(*) > 1)
                    THROW 51001, 'Hay brigadistas en varias brigadas V5. Resolver la asignación vigente antes de migrar.', 1;
                INSERT INTO ResponderProfiles (UserId, Specialty)
                    SELECT m.UserId, m.Specialty FROM BrigadeMembers m
                    INNER JOIN Users u ON u.UserId = m.UserId WHERE u.Role = 'Brigadista';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_BrigadeMembers_UserId",
                table: "BrigadeMembers",
                column: "UserId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OperationalEntries_IncidentId",
                table: "OperationalEntries",
                column: "IncidentId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OperationalEntries");

            migrationBuilder.DropTable(
                name: "ResponderProfiles");

            migrationBuilder.DropIndex(
                name: "IX_BrigadeMembers_UserId",
                table: "BrigadeMembers");

            migrationBuilder.DropColumn(
                name: "Message",
                table: "NotificationEntries");

            migrationBuilder.DropColumn(
                name: "ModuleId",
                table: "NotificationEntries");

            migrationBuilder.DropColumn(
                name: "ClosedByUserId",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "MailboxClosedAtUtc",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "MembersNotifiedAtUtc",
                table: "Callouts");
        }
    }
}
