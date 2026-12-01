using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Univalle.Emergencias.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class UnifySprint3Mailbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // En la rama de coordinación solo el encargado que cerró el incidente podía cerrar su buzón.
            migrationBuilder.Sql("""
                UPDATE c
                SET ClosedAtUtc = i.MailboxClosedAtUtc, ClosedByUserId = i.ClosedByUserId
                FROM SuggestionMailboxClosures c JOIN Incidents i ON i.IncidentId = c.IncidentId
                WHERE i.MailboxClosedAtUtc < c.ClosedAtUtc;

                INSERT INTO SuggestionMailboxClosures (IncidentId, ClosedAtUtc, ClosedByUserId)
                SELECT i.IncidentId, i.MailboxClosedAtUtc, i.ClosedByUserId
                FROM Incidents i
                WHERE i.MailboxClosedAtUtc IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM SuggestionMailboxClosures c WHERE c.IncidentId = i.IncidentId);
                """);
            migrationBuilder.DropColumn(
                name: "MailboxClosedAtUtc",
                table: "Incidents");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "MailboxClosedAtUtc",
                table: "Incidents",
                type: "datetimeoffset",
                nullable: true);
            migrationBuilder.Sql("""
                UPDATE i SET MailboxClosedAtUtc = c.ClosedAtUtc
                FROM Incidents i JOIN SuggestionMailboxClosures c ON c.IncidentId = i.IncidentId;
                """);
        }
    }
}
