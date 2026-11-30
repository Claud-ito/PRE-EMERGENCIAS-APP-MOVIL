using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Univalle.Emergencias.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Al05V5AccountsMedicalReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletedAtUtc",
                table: "Users",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EmailVerifiedAtUtc",
                table: "Users",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Age",
                table: "InjuryRecords",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "CareType",
                table: "InjuryRecords",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Externa");

            migrationBuilder.AddColumn<string>(
                name: "Career",
                table: "InjuryRecords",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: false,
                defaultValue: "No aplica");

            migrationBuilder.AddColumn<string>(
                name: "DamageLevel",
                table: "InjuryRecords",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Leve");

            migrationBuilder.AddColumn<string>(
                name: "Injury",
                table: "InjuryRecords",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "InjuryDescription",
                table: "InjuryRecords",
                type: "nvarchar(1500)",
                maxLength: 1500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PatientName",
                table: "InjuryRecords",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UpdatedAtUtc",
                table: "InjuryRecords",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "UpdatedByUserId",
                table: "InjuryRecords",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AuthorizedEmails",
                columns: table => new
                {
                    AuthorizedEmailId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Email = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    NormalizedEmail = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    Roles = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ModuleId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    BrigadeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthorizedEmails", x => x.AuthorizedEmailId);
                });

            migrationBuilder.CreateTable(
                name: "IncidentFinalReports",
                columns: table => new
                {
                    ReportId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    Consequences = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    Cause = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    ActionsTaken = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentFinalReports", x => x.ReportId);
                    table.ForeignKey(
                        name: "FK_IncidentFinalReports_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "IncidentId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PendingRegistrations",
                columns: table => new
                {
                    PendingRegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Email = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    NormalizedEmail = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    Username = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    NormalizedUsername = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Role = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    PasswordSalt = table.Column<byte[]>(type: "varbinary(16)", maxLength: 16, nullable: false),
                    PasswordHash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: false),
                    PasswordIterations = table.Column<int>(type: "int", nullable: false),
                    CodeHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CodeExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastCodeSentAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FailedAttempts = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingRegistrations", x => x.PendingRegistrationId);
                });

            // Las cuentas existentes ya fueron creadas por el equipo con correos conocidos.
            migrationBuilder.Sql("UPDATE [Users] SET [EmailVerifiedAtUtc] = [CreatedAtUtc] WHERE [EmailVerifiedAtUtc] IS NULL;");

            // RF02 V5: las cuentas administrativas existentes quedan en la lista de correos autorizados.
            // El líder conserva el vínculo con la brigada que lidera.
            migrationBuilder.Sql(@"
INSERT INTO [AuthorizedEmails] ([AuthorizedEmailId], [Email], [NormalizedEmail], [Roles], [ModuleId], [BrigadeId],
    [CreatedByUserId], [UpdatedByUserId], [CreatedAtUtc], [UpdatedAtUtc])
SELECT NEWID(), u.[Email], u.[NormalizedEmail], u.[Role], NULL,
    (SELECT TOP 1 b.[BrigadeId] FROM [Brigades] b WHERE b.[LeaderUserId] = u.[UserId] AND u.[Role] = N'LiderBrigada' ORDER BY b.[IsActive] DESC, b.[Name]),
    NULL, NULL, SYSUTCDATETIME(), SYSUTCDATETIME()
FROM [Users] u
WHERE u.[Role] <> N'ComunidadTestigo'
  AND NOT EXISTS (SELECT 1 FROM [AuthorizedEmails] a WHERE a.[NormalizedEmail] = u.[NormalizedEmail]);");

            // Las fichas de la plantilla de ensayo pasan a los campos definitivos antes de quitar la columna JSON.
            migrationBuilder.Sql(@"
UPDATE [InjuryRecords] SET
    [PatientName] = COALESCE(NULLIF(LEFT(JSON_VALUE([TestClinicalDraftJson], '$.PatientAlias'), 150), N''), N'Sin registrar'),
    [Age] = COALESCE(TRY_CAST(JSON_VALUE([TestClinicalDraftJson], '$.Age') AS int), 0),
    [Injury] = COALESCE(NULLIF(LEFT(JSON_VALUE([TestClinicalDraftJson], '$.Observations'), 200), N''), N'Sin registrar'),
    [InjuryDescription] = LEFT(CONCAT_WS(N' | ',
        JSON_VALUE([TestClinicalDraftJson], '$.Observations'),
        JSON_VALUE([TestClinicalDraftJson], '$.CareProvided'),
        JSON_VALUE([TestClinicalDraftJson], '$.Report')), 1500)
WHERE [TestClinicalDraftJson] IS NOT NULL AND ISJSON([TestClinicalDraftJson]) = 1;");
            migrationBuilder.Sql(@"
UPDATE [InjuryRecords] SET [PatientName] = N'Sin registrar' WHERE [PatientName] = N'';
UPDATE [InjuryRecords] SET [Injury] = N'Sin registrar' WHERE [Injury] = N'';
UPDATE [InjuryRecords] SET [InjuryDescription] = N'Sin registrar' WHERE [InjuryDescription] = N'';");

            migrationBuilder.DropColumn(
                name: "TestClinicalDraftJson",
                table: "InjuryRecords");

            migrationBuilder.CreateIndex(
                name: "IX_Users_DeletedAtUtc_Role_IsActive",
                table: "Users",
                columns: new[] { "DeletedAtUtc", "Role", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_AuthorizedEmails_BrigadeId",
                table: "AuthorizedEmails",
                column: "BrigadeId");

            migrationBuilder.CreateIndex(
                name: "IX_AuthorizedEmails_ModuleId",
                table: "AuthorizedEmails",
                column: "ModuleId");

            migrationBuilder.CreateIndex(
                name: "IX_AuthorizedEmails_NormalizedEmail",
                table: "AuthorizedEmails",
                column: "NormalizedEmail",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentFinalReports_IncidentId",
                table: "IncidentFinalReports",
                column: "IncidentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PendingRegistrations_CodeExpiresAtUtc",
                table: "PendingRegistrations",
                column: "CodeExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_PendingRegistrations_NormalizedEmail",
                table: "PendingRegistrations",
                column: "NormalizedEmail",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuthorizedEmails");

            migrationBuilder.DropTable(
                name: "IncidentFinalReports");

            migrationBuilder.DropTable(
                name: "PendingRegistrations");

            migrationBuilder.DropIndex(
                name: "IX_Users_DeletedAtUtc_Role_IsActive",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "DeletedAtUtc",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "EmailVerifiedAtUtc",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Age",
                table: "InjuryRecords");

            migrationBuilder.DropColumn(
                name: "CareType",
                table: "InjuryRecords");

            migrationBuilder.DropColumn(
                name: "Career",
                table: "InjuryRecords");

            migrationBuilder.DropColumn(
                name: "DamageLevel",
                table: "InjuryRecords");

            migrationBuilder.DropColumn(
                name: "Injury",
                table: "InjuryRecords");

            migrationBuilder.DropColumn(
                name: "InjuryDescription",
                table: "InjuryRecords");

            migrationBuilder.DropColumn(
                name: "PatientName",
                table: "InjuryRecords");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "InjuryRecords");

            migrationBuilder.DropColumn(
                name: "UpdatedByUserId",
                table: "InjuryRecords");

            migrationBuilder.AddColumn<string>(
                name: "TestClinicalDraftJson",
                table: "InjuryRecords",
                type: "nvarchar(max)",
                nullable: true);
        }
    }
}
