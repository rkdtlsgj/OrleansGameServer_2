using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrleansGameServer.Migrations
{
    /// <inheritdoc />
    public partial class AddCharacterEquipment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_player_characters_valid",
                table: "player_characters");

            migrationBuilder.DropCheckConstraint(
                name: "ck_dungeon_runs_valid",
                table: "dungeon_runs");

            migrationBuilder.AddColumn<long>(
                name: "equipment_version",
                table: "player_characters",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "equipment_definition_id",
                table: "dungeon_runs",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "player_equipment",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    equipment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    definition_id = table.Column<int>(type: "integer", nullable: false),
                    slot = table.Column<int>(type: "integer", nullable: false),
                    source_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    equipped_character_id = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_player_equipment", x => new { x.account_id, x.equipment_id });
                    table.CheckConstraint("ck_player_equipment_valid", "equipment_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND source_run_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND definition_id > 0 AND slot IN (1, 2)\r\nAND (equipped_character_id IS NULL OR equipped_character_id > 0)");
                    table.ForeignKey(
                        name: "fk_player_equipment_accounts",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_player_equipment_characters",
                        columns: x => new { x.account_id, x.equipped_character_id },
                        principalTable: "player_characters",
                        principalColumns: new[] { "account_id", "character_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_player_equipment_source_runs",
                        columns: x => new { x.account_id, x.source_run_id },
                        principalTable: "dungeon_runs",
                        principalColumns: new[] { "account_id", "run_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_player_characters_valid",
                table: "player_characters",
                sql: "character_id > 0 AND level >= 1 AND current_star BETWEEN 1 AND 5 AND shard_count >= 0 AND equipment_version >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_dungeon_runs_valid",
                table: "dungeon_runs",
                sql: "account_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND run_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND connection_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND dungeon_id > 0\r\nAND (equipment_definition_id IS NULL OR equipment_definition_id > 0)\r\nAND (\r\n    (\r\n        status IN (1, 2, 3)\r\n        AND (\r\n            (star_candy_paid > 0 AND tickets_paid = 0)\r\n            OR (star_candy_paid = 0 AND tickets_paid > 0)\r\n        )\r\n        AND gold_on_clear >= 0\r\n        AND elif_on_clear >= 0\r\n        AND (gold_on_clear > 0 OR elif_on_clear > 0)\r\n    )\r\n    OR (\r\n        status = 4\r\n        AND star_candy_paid = 0\r\n        AND tickets_paid = 0\r\n        AND gold_on_clear = 0\r\n        AND elif_on_clear = 0\r\n        AND equipment_definition_id IS NULL\r\n    )\r\n)");

            migrationBuilder.CreateIndex(
                name: "ux_player_equipment_character_slot",
                table: "player_equipment",
                columns: new[] { "account_id", "equipped_character_id", "slot" },
                unique: true,
                filter: "equipped_character_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_player_equipment_source_run",
                table: "player_equipment",
                columns: new[] { "account_id", "source_run_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "player_equipment");

            migrationBuilder.DropCheckConstraint(
                name: "ck_player_characters_valid",
                table: "player_characters");

            migrationBuilder.DropCheckConstraint(
                name: "ck_dungeon_runs_valid",
                table: "dungeon_runs");

            migrationBuilder.DropColumn(
                name: "equipment_version",
                table: "player_characters");

            migrationBuilder.DropColumn(
                name: "equipment_definition_id",
                table: "dungeon_runs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_player_characters_valid",
                table: "player_characters",
                sql: "character_id > 0 AND level >= 1 AND current_star BETWEEN 1 AND 5 AND shard_count >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_dungeon_runs_valid",
                table: "dungeon_runs",
                sql: "account_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND run_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND connection_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND dungeon_id > 0\r\nAND (\r\n    (\r\n        status IN (1, 2, 3)\r\n        AND (\r\n            (star_candy_paid > 0 AND tickets_paid = 0)\r\n            OR (star_candy_paid = 0 AND tickets_paid > 0)\r\n        )\r\n        AND gold_on_clear >= 0\r\n        AND elif_on_clear >= 0\r\n        AND (gold_on_clear > 0 OR elif_on_clear > 0)\r\n    )\r\n    OR (\r\n        status = 4\r\n        AND star_candy_paid = 0\r\n        AND tickets_paid = 0\r\n        AND gold_on_clear = 0\r\n        AND elif_on_clear = 0\r\n    )\r\n)");
        }
    }
}
