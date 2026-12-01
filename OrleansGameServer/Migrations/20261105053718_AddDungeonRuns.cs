using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrleansGameServer.Migrations
{
    /// <inheritdoc />
    public partial class AddDungeonRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "dungeon_runs",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dungeon_id = table.Column<int>(type: "integer", nullable: false),
                    star_candy_paid = table.Column<long>(type: "bigint", nullable: false),
                    tickets_paid = table.Column<long>(type: "bigint", nullable: false),
                    gold_on_clear = table.Column<long>(type: "bigint", nullable: false),
                    elif_on_clear = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_dungeon_runs", x => new { x.account_id, x.run_id });
                    table.CheckConstraint("ck_dungeon_runs_valid", "account_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND run_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND connection_id <> '00000000-0000-0000-0000-000000000000'::uuid\r\nAND dungeon_id > 0 AND status IN (1, 2, 3)\r\nAND ((star_candy_paid > 0 AND tickets_paid = 0) OR (star_candy_paid = 0 AND tickets_paid > 0))\r\nAND gold_on_clear >= 0 AND elif_on_clear >= 0 AND (gold_on_clear > 0 OR elif_on_clear > 0)");
                    table.ForeignKey(
                        name: "fk_dungeon_runs_accounts",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_dungeon_runs_active_account",
                table: "dungeon_runs",
                column: "account_id",
                unique: true,
                filter: "status = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dungeon_runs");
        }
    }
}
