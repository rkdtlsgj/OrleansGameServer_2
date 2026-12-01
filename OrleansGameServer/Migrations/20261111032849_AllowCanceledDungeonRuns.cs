using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrleansGameServer.Migrations
{
    /// <inheritdoc />
    public partial class AllowCanceledDungeonRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_dungeon_runs_valid",
                table: "dungeon_runs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_dungeon_runs_valid",
                table: "dungeon_runs",
                sql: "account_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND run_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND connection_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND dungeon_id > 0\r\nAND (\r\n    (\r\n        status IN (1, 2, 3)\r\n        AND (\r\n            (star_candy_paid > 0 AND tickets_paid = 0)\r\n            OR (star_candy_paid = 0 AND tickets_paid > 0)\r\n        )\r\n        AND gold_on_clear >= 0\r\n        AND elif_on_clear >= 0\r\n        AND (gold_on_clear > 0 OR elif_on_clear > 0)\r\n    )\r\n    OR (\r\n        status = 4\r\n        AND star_candy_paid = 0\r\n        AND tickets_paid = 0\r\n        AND gold_on_clear = 0\r\n        AND elif_on_clear = 0\r\n    )\r\n)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_dungeon_runs_valid",
                table: "dungeon_runs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_dungeon_runs_valid",
                table: "dungeon_runs",
                sql: "account_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND run_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND connection_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND dungeon_id > 0 AND status IN (1, 2, 3)\r\nAND ((star_candy_paid > 0 AND tickets_paid = 0) OR (star_candy_paid = 0 AND tickets_paid > 0))\r\nAND gold_on_clear >= 0 AND elif_on_clear >= 0 AND (gold_on_clear > 0 OR elif_on_clear > 0)");
        }
    }
}
