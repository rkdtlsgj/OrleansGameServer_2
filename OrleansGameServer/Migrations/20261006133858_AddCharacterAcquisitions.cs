using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrleansGameServer.Migrations
{
    /// <inheritdoc />
    public partial class AddCharacterAcquisitions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_player_wallets_non_negative",
                table: "player_wallets");

            migrationBuilder.AddColumn<long>(
                name: "draw_points",
                table: "player_wallets",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "character_acquisitions",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    acquisition_type = table.Column<int>(type: "integer", nullable: false),
                    character_id = table.Column<int>(type: "integer", nullable: false),
                    is_new = table.Column<bool>(type: "boolean", nullable: false),
                    shards_granted = table.Column<long>(type: "bigint", nullable: false),
                    elif_spent = table.Column<long>(type: "bigint", nullable: false),
                    draw_points_granted = table.Column<long>(type: "bigint", nullable: false),
                    draw_points_spent = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_character_acquisitions", x => new { x.account_id, x.operation_id });
                    table.CheckConstraint("ck_character_acquisitions_valid", "operation_id <> '00000000-0000-0000-0000-000000000000'::uuid AND character_id > 0 AND ((is_new AND shards_granted = 0) OR (NOT is_new AND shards_granted > 0)) AND ((acquisition_type = 1 AND elif_spent > 0 AND draw_points_granted > 0 AND draw_points_spent = 0) OR (acquisition_type = 2 AND elif_spent = 0 AND draw_points_granted = 0 AND draw_points_spent > 0))");
                    table.ForeignKey(
                        name: "fk_character_acquisitions_accounts",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_player_wallets_non_negative",
                table: "player_wallets",
                sql: "gold >= 0 AND elif >= 0 AND star_candy >= 0 AND dungeon_ticket >= 0 AND draw_points >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "character_acquisitions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_player_wallets_non_negative",
                table: "player_wallets");

            migrationBuilder.DropColumn(
                name: "draw_points",
                table: "player_wallets");

            migrationBuilder.AddCheckConstraint(
                name: "ck_player_wallets_non_negative",
                table: "player_wallets",
                sql: "gold >= 0 AND elif >= 0 AND star_candy >= 0 AND dungeon_ticket >= 0");
        }
    }
}
