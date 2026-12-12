using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrleansGameServer.Migrations
{
    /// <inheritdoc />
    public partial class AddEquipmentGrowth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_player_wallets_non_negative",
                table: "player_wallets");

            migrationBuilder.DropCheckConstraint(
                name: "ck_player_equipment_valid",
                table: "player_equipment");

            migrationBuilder.AddColumn<long>(
                name: "enhancement_stones",
                table: "player_wallets",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "enhancement_level",
                table: "player_equipment",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "is_disposed",
                table: "player_equipment",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "equipment_operations",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<int>(type: "integer", nullable: false),
                    equipment_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    expected_levels = table.Column<int[]>(type: "integer[]", nullable: false),
                    gold_delta = table.Column<long>(type: "bigint", nullable: false),
                    stone_delta = table.Column<long>(type: "bigint", nullable: false),
                    new_level = table.Column<int>(type: "integer", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_equipment_operations", x => new { x.account_id, x.operation_id });
                    table.CheckConstraint("ck_equipment_operations_valid", "operation_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND cardinality(equipment_ids) BETWEEN 1 AND 50\r\nAND cardinality(equipment_ids) = cardinality(expected_levels)\r\nAND 0 <= ALL(expected_levels) AND 10 >= ALL(expected_levels)\r\nAND ((action = 1 AND gold_delta = 0 AND stone_delta > 0 AND new_level IS NULL)\r\n  OR (action = 2 AND gold_delta > 0 AND stone_delta = 0 AND new_level IS NULL)\r\n  OR (action = 3 AND cardinality(equipment_ids) = 1 AND gold_delta < 0 AND stone_delta < 0\r\n      AND new_level IS NOT NULL AND new_level BETWEEN 1 AND 10 AND new_level = expected_levels[1] + 1))");
                    table.ForeignKey(
                        name: "fk_equipment_operations_accounts",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_player_wallets_non_negative",
                table: "player_wallets",
                sql: "gold >= 0 AND elif >= 0 AND star_candy >= 0 AND dungeon_ticket >= 0 AND draw_points >= 0 AND enhancement_stones >= 0");

            migrationBuilder.CreateIndex(
                name: "ix_player_equipment_inventory",
                table: "player_equipment",
                columns: new[] { "account_id", "equipment_id" },
                filter: "NOT is_disposed");

            migrationBuilder.AddCheckConstraint(
                name: "ck_player_equipment_valid",
                table: "player_equipment",
                sql: "equipment_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND source_run_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND definition_id > 0 AND slot IN (1, 2)\r\nAND (equipped_character_id IS NULL OR equipped_character_id > 0)\r\nAND enhancement_level BETWEEN 0 AND 10\r\nAND (NOT is_disposed OR equipped_character_id IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "equipment_operations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_player_wallets_non_negative",
                table: "player_wallets");

            migrationBuilder.DropIndex(
                name: "ix_player_equipment_inventory",
                table: "player_equipment");

            migrationBuilder.DropCheckConstraint(
                name: "ck_player_equipment_valid",
                table: "player_equipment");

            migrationBuilder.DropColumn(
                name: "enhancement_stones",
                table: "player_wallets");

            migrationBuilder.DropColumn(
                name: "enhancement_level",
                table: "player_equipment");

            migrationBuilder.DropColumn(
                name: "is_disposed",
                table: "player_equipment");

            migrationBuilder.AddCheckConstraint(
                name: "ck_player_wallets_non_negative",
                table: "player_wallets",
                sql: "gold >= 0 AND elif >= 0 AND star_candy >= 0 AND dungeon_ticket >= 0 AND draw_points >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_player_equipment_valid",
                table: "player_equipment",
                sql: "equipment_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND source_run_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND definition_id > 0 AND slot IN (1, 2)\r\nAND (equipped_character_id IS NULL OR equipped_character_id > 0)");
        }
    }
}
