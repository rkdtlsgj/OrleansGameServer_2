using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrleansGameServer.Migrations
{
    /// <inheritdoc />
    public partial class AddPlayerWallets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "player_wallets",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    gold = table.Column<long>(type: "bigint", nullable: false),
                    elif = table.Column<long>(type: "bigint", nullable: false),
                    star_candy = table.Column<long>(type: "bigint", nullable: false),
                    dungeon_ticket = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_player_wallets", x => x.account_id);
                    table.CheckConstraint("ck_player_wallets_non_negative", "gold >= 0 AND elif >= 0 AND star_candy >= 0 AND dungeon_ticket >= 0");
                    table.ForeignKey(
                        name: "fk_player_wallets_accounts",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "player_wallets");
        }
    }
}
