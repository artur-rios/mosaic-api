using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ArturRios.Mosaic.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPendingKeyReplacements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pending_key_replacement",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    account_id = table.Column<long>(type: "bigint", nullable: false),
                    content_key_id = table.Column<long>(type: "bigint", nullable: true),
                    due_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pending_key_replacement", x => x.id);
                    table.ForeignKey(
                        name: "fk_pending_key_replacement_account_account_id",
                        column: x => x.account_id,
                        principalTable: "account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pending_key_replacement_content_key_content_key_id",
                        column: x => x.content_key_id,
                        principalTable: "content_key",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pending_key_replacement_account_id_content_key_id",
                table: "pending_key_replacement",
                columns: new[] { "account_id", "content_key_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pending_key_replacement_account_id_vault_key",
                table: "pending_key_replacement",
                column: "account_id",
                unique: true,
                filter: "content_key_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_pending_key_replacement_content_key_id",
                table: "pending_key_replacement",
                column: "content_key_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pending_key_replacement");
        }
    }
}
