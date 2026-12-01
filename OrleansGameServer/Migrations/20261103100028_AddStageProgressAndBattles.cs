using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrleansGameServer.Migrations
{
    /// <inheritdoc />
    public partial class AddStageProgressAndBattles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "player_stage_progress",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    highest_cleared_stage_id = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    next_battle_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValue: new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)))
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_player_stage_progress", x => x.account_id);
                    table.CheckConstraint("ck_player_stage_progress_valid", "highest_cleared_stage_id >= 0");
                    table.ForeignKey(
                        name: "fk_player_stage_progress_accounts",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stage_battles",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stage_id = table.Column<int>(type: "integer", nullable: false),
                    monster_id = table.Column<int>(type: "integer", nullable: false),
                    outcome = table.Column<int>(type: "integer", nullable: false),
                    rounds = table.Column<int>(type: "integer", nullable: false),
                    player_hp = table.Column<long>(type: "bigint", nullable: false),
                    enemy_hp = table.Column<long>(type: "bigint", nullable: false),
                    is_first_clear = table.Column<bool>(type: "boolean", nullable: false),
                    gold_granted = table.Column<long>(type: "bigint", nullable: false),
                    elif_granted = table.Column<long>(type: "bigint", nullable: false),
                    highest_cleared_stage_id = table.Column<int>(type: "integer", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    next_battle_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stage_battles", x => new { x.account_id, x.operation_id });
                    table.CheckConstraint("ck_stage_battles_valid", "operation_id <> '00000000-0000-0000-0000-000000000000'::uuid AND stage_id > 0 AND monster_id > 0 AND rounds BETWEEN 1 AND 100 AND player_hp >= 0 AND enemy_hp >= 0 AND gold_granted >= 0 AND elif_granted >= 0 AND highest_cleared_stage_id >= 0 AND next_battle_at_utc > created_at_utc AND ((outcome = 1 AND player_hp > 0 AND enemy_hp = 0 AND highest_cleared_stage_id >= stage_id) OR (outcome = 2 AND player_hp = 0 AND enemy_hp > 0) OR (outcome = 3 AND rounds = 100 AND player_hp > 0 AND enemy_hp > 0)) AND (outcome = 1 OR (gold_granted = 0 AND elif_granted = 0 AND NOT is_first_clear)) AND (NOT is_first_clear OR (outcome = 1 AND highest_cleared_stage_id = stage_id)) AND (is_first_clear OR elif_granted = 0)");
                    table.ForeignKey(
                        name: "fk_stage_battles_accounts",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_stage_battles_first_clear",
                table: "stage_battles",
                columns: new[] { "account_id", "stage_id" },
                unique: true,
                filter: "is_first_clear");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "player_stage_progress");

            migrationBuilder.DropTable(
                name: "stage_battles");
        }
    }
}
