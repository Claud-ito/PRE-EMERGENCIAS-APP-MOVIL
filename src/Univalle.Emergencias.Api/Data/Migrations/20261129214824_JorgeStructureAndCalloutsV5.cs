using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Univalle.Emergencias.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class JorgeStructureAndCalloutsV5 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM Brigades b WHERE
                    (SELECT COUNT(*) FROM BrigadeModuleAssignments a WHERE a.BrigadeId=b.BrigadeId AND a.EndedAtUtc IS NULL) <> 1)
                    OR EXISTS (SELECT 1 FROM LocationModules m WHERE NOT EXISTS
                    (SELECT 1 FROM BrigadeModuleAssignments a WHERE a.ModuleId=m.ModuleId AND a.EndedAtUtc IS NULL))
                    THROW 51001, 'V5: revisar modulos o brigadas sin pareja unica vigente.', 1;
                """);

            migrationBuilder.DropPrimaryKey(
                name: "PK_Callouts",
                table: "Callouts");

            migrationBuilder.DropIndex(
                name: "IX_BrigadeModuleAssignments_BrigadeId",
                table: "BrigadeModuleAssignments");

            migrationBuilder.AddColumn<string>(
                name: "ConfirmedNormalizedEmail",
                table: "Users",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AutoEnabledAtReport",
                table: "Incidents",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ModuleId",
                table: "Callouts",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "BrigadeId",
                table: "Callouts",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "ResponsibleUserId",
                table: "Callouts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ModuleId",
                table: "Brigades",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.Sql("""
                UPDATE b SET ModuleId=a.ModuleId FROM Brigades b JOIN BrigadeModuleAssignments a
                    ON a.BrigadeId=b.BrigadeId AND a.EndedAtUtc IS NULL;
                IF EXISTS (SELECT 1 FROM Callouts c WHERE (SELECT COUNT(*) FROM Incidents i JOIN BrigadeModuleAssignments a
                    ON a.ModuleId=i.ModuleId WHERE i.IncidentId=c.IncidentId AND a.LeaderUserId=c.RecipientUserId
                    AND a.StartedAtUtc<=c.OccurredAtUtc AND (a.EndedAtUtc IS NULL OR a.EndedAtUtc>c.OccurredAtUtc))<>1)
                    THROW 51002, 'V5: revisar convocatoria historica sin brigada identificable.', 1;
                UPDATE c SET ModuleId=i.ModuleId, BrigadeId=a.BrigadeId, ResponsibleUserId=c.SenderUserId
                    FROM Callouts c JOIN Incidents i ON i.IncidentId=c.IncidentId JOIN BrigadeModuleAssignments a
                    ON a.ModuleId=i.ModuleId AND a.LeaderUserId=c.RecipientUserId AND a.StartedAtUtc<=c.OccurredAtUtc
                    AND (a.EndedAtUtc IS NULL OR a.EndedAtUtc>c.OccurredAtUtc);
                UPDATE Incidents SET AutoEnabledAtReport=1 WHERE AutoDueAtUtc IS NOT NULL;
                """);

            migrationBuilder.AddPrimaryKey(
                name: "PK_Callouts",
                table: "Callouts",
                columns: new[] { "IncidentId", "ModuleId" });

            migrationBuilder.CreateTable(
                name: "ModuleLeaderAuthorizations",
                columns: table => new
                {
                    ModuleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModuleCode = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    NormalizedEmail = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModuleLeaderAuthorizations", x => x.ModuleId);
                });

            migrationBuilder.Sql("""
                INSERT INTO ModuleLeaderAuthorizations(ModuleId,ModuleCode,NormalizedEmail)
                    SELECT m.ModuleId,m.Code,u.NormalizedEmail FROM LocationModules m JOIN Brigades b ON b.ModuleId=m.ModuleId
                    JOIN Users u ON u.UserId=b.LeaderUserId;
                """);

            migrationBuilder.CreateTable(
                name: "SpecialtyResult",
                columns: table => new
                {
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModuleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Specialty = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Result = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RecordedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpecialtyResult", x => new { x.IncidentId, x.ModuleId, x.Specialty });
                    table.ForeignKey(
                        name: "FK_SpecialtyResult_Callouts_IncidentId_ModuleId",
                        columns: x => new { x.IncidentId, x.ModuleId },
                        principalTable: "Callouts",
                        principalColumns: new[] { "IncidentId", "ModuleId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Brigades_ModuleId",
                table: "Brigades",
                column: "ModuleId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BrigadeModuleAssignments_BrigadeId",
                table: "BrigadeModuleAssignments",
                column: "BrigadeId",
                unique: true,
                filter: "[EndedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ModuleLeaderAuthorizations_ModuleCode",
                table: "ModuleLeaderAuthorizations",
                column: "ModuleCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ModuleLeaderAuthorizations_NormalizedEmail",
                table: "ModuleLeaderAuthorizations",
                column: "NormalizedEmail",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Brigades_LocationModules_ModuleId",
                table: "Brigades",
                column: "ModuleId",
                principalTable: "LocationModules",
                principalColumn: "ModuleId",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Brigades_LocationModules_ModuleId",
                table: "Brigades");

            migrationBuilder.DropTable(
                name: "ModuleLeaderAuthorizations");

            migrationBuilder.DropTable(
                name: "SpecialtyResult");

            migrationBuilder.DropPrimaryKey(
                name: "PK_Callouts",
                table: "Callouts");

            migrationBuilder.DropIndex(
                name: "IX_Brigades_ModuleId",
                table: "Brigades");

            migrationBuilder.DropIndex(
                name: "IX_BrigadeModuleAssignments_BrigadeId",
                table: "BrigadeModuleAssignments");

            migrationBuilder.DropColumn(
                name: "ConfirmedNormalizedEmail",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AutoEnabledAtReport",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ModuleId",
                table: "Callouts");

            migrationBuilder.DropColumn(
                name: "BrigadeId",
                table: "Callouts");

            migrationBuilder.DropColumn(
                name: "ResponsibleUserId",
                table: "Callouts");

            migrationBuilder.DropColumn(
                name: "ModuleId",
                table: "Brigades");

            migrationBuilder.AddPrimaryKey(
                name: "PK_Callouts",
                table: "Callouts",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_BrigadeModuleAssignments_BrigadeId",
                table: "BrigadeModuleAssignments",
                column: "BrigadeId");
        }
    }
}
