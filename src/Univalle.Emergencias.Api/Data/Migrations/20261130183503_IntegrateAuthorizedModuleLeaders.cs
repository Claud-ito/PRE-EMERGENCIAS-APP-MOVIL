using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Univalle.Emergencias.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class IntegrateAuthorizedModuleLeaders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LeaderModuleCode",
                table: "AuthorizedEmails",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM AuthorizedEmails a JOIN Brigades b ON b.BrigadeId=a.BrigadeId
                           WHERE a.ModuleId IS NOT NULL AND a.ModuleId<>b.ModuleId)
                    THROW 51003, 'Revisar vinculos administrativos de modulo y brigada incompatibles.', 1;
                UPDATE a SET ModuleId=b.ModuleId FROM AuthorizedEmails a JOIN Brigades b ON b.BrigadeId=a.BrigadeId;
                IF EXISTS (SELECT 1 FROM ModuleLeaderAuthorizations g JOIN AuthorizedEmails a
                           ON a.NormalizedEmail=g.NormalizedEmail WHERE a.ModuleId IS NOT NULL AND a.ModuleId<>g.ModuleId)
                    THROW 51004, 'Revisar el modulo oficial del lider antes de integrar.', 1;
                INSERT INTO AuthorizedEmails(AuthorizedEmailId, Email, NormalizedEmail, Roles, ModuleId, CreatedAtUtc, UpdatedAtUtc)
                    SELECT NEWID(), g.NormalizedEmail, g.NormalizedEmail, 'LiderBrigada', g.ModuleId, SYSUTCDATETIME(), SYSUTCDATETIME()
                    FROM ModuleLeaderAuthorizations g WHERE NOT EXISTS
                    (SELECT 1 FROM AuthorizedEmails a WHERE a.NormalizedEmail=g.NormalizedEmail OR a.ModuleId=g.ModuleId AND
                        ','+a.Roles+',' LIKE '%,LiderBrigada,%');
                UPDATE a SET ModuleId=g.ModuleId, LeaderModuleCode=g.ModuleCode FROM AuthorizedEmails a
                    JOIN ModuleLeaderAuthorizations g ON a.NormalizedEmail=g.NormalizedEmail
                    WHERE ','+a.Roles+',' LIKE '%,LiderBrigada,%';
                UPDATE a SET LeaderModuleCode=m.Code, BrigadeId=b.BrigadeId FROM AuthorizedEmails a
                    JOIN LocationModules m ON m.ModuleId=a.ModuleId JOIN Brigades b ON b.ModuleId=m.ModuleId
                    WHERE ','+a.Roles+',' LIKE '%,LiderBrigada,%';
                """);
            migrationBuilder.CreateIndex(
                name: "IX_AuthorizedEmails_LeaderModuleCode",
                table: "AuthorizedEmails",
                column: "LeaderModuleCode",
                unique: true,
                filter: "[LeaderModuleCode] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AuthorizedEmails_LeaderModuleCode",
                table: "AuthorizedEmails");

            migrationBuilder.DropColumn(
                name: "LeaderModuleCode",
                table: "AuthorizedEmails");
        }
    }
}
