using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MtgDecks.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConfirmacaoDeEmail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmailConfirmationCodes",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    CodeHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "datetime", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetime", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailConfirmationCodes", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_EmailConfirmationCodes_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            // A conta só entra com o e-mail confirmado (ADR 0013). As contas criadas antes disso (o app ainda não foi
            // publicado; só há contas de teste) ficam confirmadas, para não perderem o acesso.
            migrationBuilder.Sql("UPDATE `Users` SET `EmailConfirmed` = TRUE WHERE `EmailConfirmed` = FALSE;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // As contas confirmadas no Up continuam confirmadas: não dá para saber quais não eram.
            migrationBuilder.DropTable(
                name: "EmailConfirmationCodes");
        }
    }
}
