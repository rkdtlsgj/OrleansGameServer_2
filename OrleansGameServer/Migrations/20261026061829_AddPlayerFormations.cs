using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrleansGameServer.Migrations
{
    /// <inheritdoc />
    public partial class AddPlayerFormations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "player_formations",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    main_character_id = table.Column<int>(type: "integer", nullable: false),
                    sub_character_1_id = table.Column<int>(type: "integer", nullable: true),
                    sub_character_2_id = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_player_formations", x => x.account_id);
                    table.CheckConstraint("ck_player_formations_valid", "main_character_id > 0 AND version >= 1 AND (sub_character_1_id IS NULL OR sub_character_1_id > 0) AND (sub_character_2_id IS NULL OR sub_character_2_id > 0) AND (sub_character_1_id IS NULL OR main_character_id <> sub_character_1_id) AND (sub_character_2_id IS NULL OR main_character_id <> sub_character_2_id) AND (sub_character_1_id IS NULL OR sub_character_2_id IS NULL OR sub_character_1_id <> sub_character_2_id)");
                    table.ForeignKey(
                        name: "fk_player_formations_accounts",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_player_formations_main_characters",
                        columns: x => new { x.account_id, x.main_character_id },
                        principalTable: "player_characters",
                        principalColumns: new[] { "account_id", "character_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_player_formations_sub1_characters",
                        columns: x => new { x.account_id, x.sub_character_1_id },
                        principalTable: "player_characters",
                        principalColumns: new[] { "account_id", "character_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_player_formations_sub2_characters",
                        columns: x => new { x.account_id, x.sub_character_2_id },
                        principalTable: "player_characters",
                        principalColumns: new[] { "account_id", "character_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_player_formations_account_id_main_character_id",
                table: "player_formations",
                columns: new[] { "account_id", "main_character_id" });

            migrationBuilder.CreateIndex(
                name: "IX_player_formations_account_id_sub_character_1_id",
                table: "player_formations",
                columns: new[] { "account_id", "sub_character_1_id" });

            migrationBuilder.CreateIndex(
                name: "IX_player_formations_account_id_sub_character_2_id",
                table: "player_formations",
                columns: new[] { "account_id", "sub_character_2_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "player_formations");
        }
    }
}
