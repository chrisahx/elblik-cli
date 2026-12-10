using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elblik.Cli.Storage.Migrations
{
    /// <inheritdoc />
    public partial class OwnedKeyCleanup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FileConfigRoot",
                table: "Credentials",
                type: "TEXT",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "PendingKeyCleanups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    KeyProvider = table.Column<string>(type: "TEXT", nullable: false),
                    FileConfigRoot = table.Column<string>(type: "TEXT", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingKeyCleanups", x => x.Id);
                    table.CheckConstraint("CK_single_cleanup", "Id = 1");
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PendingKeyCleanups");

            migrationBuilder.DropColumn(name: "FileConfigRoot", table: "Credentials");
        }
    }
}
