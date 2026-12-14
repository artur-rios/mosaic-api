using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ArturRios.Mosaic.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_content_key_account_id_personal",
                table: "content_key");

            migrationBuilder.AddColumn<int>(
                name: "vault_key_version",
                table: "vault_envelope",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "replaced_at",
                table: "content_key",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "replaces_id",
                table: "content_key",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "key_replacement_claim",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    account_id = table.Column<long>(type: "bigint", nullable: false),
                    device_id = table.Column<long>(type: "bigint", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_key_replacement_claim", x => x.id);
                    table.ForeignKey(
                        name: "fk_key_replacement_claim_account_account_id",
                        column: x => x.account_id,
                        principalTable: "account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_key_replacement_claim_device_device_id",
                        column: x => x.device_id,
                        principalTable: "device",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_content_key_account_id_personal",
                table: "content_key",
                column: "account_id",
                unique: true,
                filter: "kind = 'Personal' AND retired_at IS NULL AND replaced_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_content_key_replaces_id",
                table: "content_key",
                column: "replaces_id",
                unique: true,
                filter: "replaces_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_key_replacement_claim_account_id",
                table: "key_replacement_claim",
                column: "account_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_key_replacement_claim_device_id",
                table: "key_replacement_claim",
                column: "device_id");

            migrationBuilder.AddForeignKey(
                name: "fk_content_key_content_key_replaces_id",
                table: "content_key",
                column: "replaces_id",
                principalTable: "content_key",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            // A full device removed before UC-59 recorded the vault key alone as due: each content key the vault kept is
            // due with it now, from the same date, as a removal records them from now on.
            migrationBuilder.Sql("""
                INSERT INTO pending_key_replacement (account_id, content_key_id, due_since)
                SELECT due.account_id, key.id, due.due_since
                FROM pending_key_replacement AS due
                JOIN content_key AS key ON key.account_id = due.account_id AND key.retired_at IS NULL
                WHERE due.content_key_id IS NULL
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_content_key_content_key_replaces_id",
                table: "content_key");

            migrationBuilder.DropTable(
                name: "key_replacement_claim");

            migrationBuilder.DropIndex(
                name: "ix_content_key_account_id_personal",
                table: "content_key");

            migrationBuilder.DropIndex(
                name: "ix_content_key_replaces_id",
                table: "content_key");

            migrationBuilder.DropColumn(
                name: "vault_key_version",
                table: "vault_envelope");

            migrationBuilder.DropColumn(
                name: "replaced_at",
                table: "content_key");

            migrationBuilder.DropColumn(
                name: "replaces_id",
                table: "content_key");

            migrationBuilder.CreateIndex(
                name: "ix_content_key_account_id_personal",
                table: "content_key",
                column: "account_id",
                unique: true,
                filter: "kind = 'Personal' AND retired_at IS NULL");
        }
    }
}
