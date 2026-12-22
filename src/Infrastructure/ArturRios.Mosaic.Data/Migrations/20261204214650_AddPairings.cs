using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ArturRios.Mosaic.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPairings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "device_key_grant",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    device_id = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    content_key_id = table.Column<long>(type: "bigint", nullable: true),
                    sealed_key = table.Column<byte[]>(type: "bytea", maxLength: 512, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_key_grant", x => x.id);
                    table.ForeignKey(
                        name: "fk_device_key_grant_content_key_content_key_id",
                        column: x => x.content_key_id,
                        principalTable: "content_key",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_device_key_grant_device_device_id",
                        column: x => x.device_id,
                        principalTable: "device",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pairing",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    public_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<long>(type: "bigint", nullable: false),
                    creator_device_id = table.Column<long>(type: "bigint", nullable: false),
                    secret_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    code_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    claim_token_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                    device_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requester_encryption_public_key = table.Column<byte[]>(type: "bytea", nullable: true),
                    requester_signing_public_key = table.Column<byte[]>(type: "bytea", nullable: true),
                    requester_device_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    requester_platform = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    requester_client = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pairing", x => x.id);
                    table.ForeignKey(
                        name: "fk_pairing_account_account_id",
                        column: x => x.account_id,
                        principalTable: "account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pairing_device_creator_device_id",
                        column: x => x.creator_device_id,
                        principalTable: "device",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pairing_key",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    pairing_id = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    content_key_id = table.Column<long>(type: "bigint", nullable: true),
                    content_key_public_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sealed_key = table.Column<byte[]>(type: "bytea", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pairing_key", x => x.id);
                    table.ForeignKey(
                        name: "fk_pairing_key_content_key_content_key_id",
                        column: x => x.content_key_id,
                        principalTable: "content_key",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pairing_key_pairing_pairing_id",
                        column: x => x.pairing_id,
                        principalTable: "pairing",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_device_key_grant_content_key_id",
                table: "device_key_grant",
                column: "content_key_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_key_grant_device_id_content_key_id",
                table: "device_key_grant",
                columns: new[] { "device_id", "content_key_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_device_key_grant_device_id_vault_key",
                table: "device_key_grant",
                column: "device_id",
                unique: true,
                filter: "kind = 'VaultKey'");

            migrationBuilder.CreateIndex(
                name: "ix_pairing_account_id",
                table: "pairing",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_pairing_claim_token_hash",
                table: "pairing",
                column: "claim_token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pairing_code_hash_in_use",
                table: "pairing",
                column: "code_hash",
                unique: true,
                filter: "status IN ('Open', 'Requested', 'Approved')");

            migrationBuilder.CreateIndex(
                name: "ix_pairing_creator_device_id",
                table: "pairing",
                column: "creator_device_id");

            migrationBuilder.CreateIndex(
                name: "ix_pairing_public_id",
                table: "pairing",
                column: "public_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pairing_key_content_key_id",
                table: "pairing_key",
                column: "content_key_id");

            migrationBuilder.CreateIndex(
                name: "ix_pairing_key_pairing_id_content_key_id",
                table: "pairing_key",
                columns: new[] { "pairing_id", "content_key_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "device_key_grant");

            migrationBuilder.DropTable(
                name: "pairing_key");

            migrationBuilder.DropTable(
                name: "pairing");
        }
    }
}
