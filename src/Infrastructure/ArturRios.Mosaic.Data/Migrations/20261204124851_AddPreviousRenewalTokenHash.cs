using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ArturRios.Mosaic.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPreviousRenewalTokenHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "previous_renewal_token_hash",
                table: "device_session",
                type: "bytea",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_device_session_previous_renewal_token_hash",
                table: "device_session",
                column: "previous_renewal_token_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_device_session_previous_renewal_token_hash",
                table: "device_session");

            migrationBuilder.DropColumn(
                name: "previous_renewal_token_hash",
                table: "device_session");
        }
    }
}
