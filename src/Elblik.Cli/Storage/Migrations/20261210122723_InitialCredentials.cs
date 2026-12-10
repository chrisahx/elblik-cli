using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elblik.Cli.Storage.Migrations
{
    /// <inheritdoc />
    public partial class InitialCredentials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Credentials",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    Payload = table.Column<byte[]>(type: "BLOB", nullable: false),
                    KeyProvider = table.Column<string>(type: "TEXT", nullable: false),
                    AccessReuseUntil = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    RefreshExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Credentials", x => x.Id);
                    table.CheckConstraint("CK_single_credential", "Id = 1");
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "Credentials");
        }
    }
}
