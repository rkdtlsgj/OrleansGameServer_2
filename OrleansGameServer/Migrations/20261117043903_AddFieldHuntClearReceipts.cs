using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrleansGameServer.Migrations
{
    /// <inheritdoc />
    public partial class AddFieldHuntClearReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "field_hunt_clear_receipts",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hunt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_number = table.Column<int>(type: "integer", nullable: false),
                    stage_id = table.Column<int>(type: "integer", nullable: false),
                    stage_name = table.Column<string>(type: "text", nullable: false),
                    player_hp = table.Column<long>(type: "bigint", nullable: false),
                    player_max_hp = table.Column<long>(type: "bigint", nullable: false),
                    player_position_mm = table.Column<int>(type: "integer", nullable: false),
                    is_first_clear = table.Column<bool>(type: "boolean", nullable: false),
                    gold_granted = table.Column<long>(type: "bigint", nullable: false),
                    elif_granted = table.Column<long>(type: "bigint", nullable: false),
                    highest_cleared_stage_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_field_hunt_clear_receipts", x => new { x.account_id, x.hunt_id, x.attempt_number });
                    table.CheckConstraint("ck_field_hunt_clear_receipts_valid", "hunt_id <> '00000000-0000-0000-0000-000000000000'::uuid AND attempt_number > 0\r\nAND stage_id BETWEEN 1 AND 10 AND highest_cleared_stage_id BETWEEN stage_id AND 10\r\nAND player_hp > 0 AND player_max_hp >= player_hp AND player_position_mm >= 0\r\nAND gold_granted >= 0 AND elif_granted >= 0\r\nAND (NOT is_first_clear OR highest_cleared_stage_id = stage_id)\r\nAND (is_first_clear OR elif_granted = 0)");
                    table.ForeignKey(
                        name: "fk_field_hunt_clear_receipts_accounts",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "field_hunt_progress",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    highest_cleared_stage_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_field_hunt_progress", x => x.account_id);
                    table.CheckConstraint("ck_field_hunt_progress_valid", "highest_cleared_stage_id BETWEEN 0 AND 10");
                    table.ForeignKey(
                        name: "fk_field_hunt_progress_accounts",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_field_hunt_clear_receipts_first_clear",
                table: "field_hunt_clear_receipts",
                columns: new[] { "account_id", "stage_id" },
                unique: true,
                filter: "is_first_clear");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "field_hunt_clear_receipts");

            migrationBuilder.DropTable(
                name: "field_hunt_progress");
        }
    }
}
