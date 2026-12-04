using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ArturRios.Mosaic.Data.Migrations
{
    /// <summary>
    ///     A content key's kind (UC-10): <c>Personal</c> for the vault's one personal key, <c>Project</c> for a project's,
    ///     so a device joining the vault knows which key is its personal one, with at most one personal key per account
    ///     that is not retired.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The keys stored before it are marked here. Every vault so far was created by UC-09, whose clients send only
    ///         the personal key: the app and the CLI know no project until projects exist (M-04, UC-28), so their
    ///         <c>DeviceProjects</c> is empty and an account holds exactly one content key, its personal one.
    ///     </para>
    ///     <para>
    ///         That is not taken on trust: only an account with exactly one key that is not retired has it marked
    ///         <c>Personal</c>. An account with several, which no client of this version makes, has none marked: every key
    ///         is <c>Project</c>, and a device joining that vault says it cannot tell the personal key
    ///         (<c>PersonalKeyUnknownError</c>) rather than take a project's key for it, whose items that project's agents
    ///         could read. Retired keys, which UC-59 makes, are <c>Project</c> too: the index ignores them.
    ///     </para>
    /// </remarks>
    public partial class AddContentKeyKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Every key a project's at first, then each account's only current key its personal one.
            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "content_key",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Project");

            migrationBuilder.Sql(
                """
                UPDATE content_key SET kind = 'Personal'
                WHERE retired_at IS NULL
                  AND account_id IN (
                    SELECT account_id FROM content_key
                    WHERE retired_at IS NULL
                    GROUP BY account_id
                    HAVING count(*) = 1);
                """);

            // The kind is the client's to send from now on: no default.
            migrationBuilder.AlterColumn<string>(
                name: "kind",
                table: "content_key",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldDefaultValue: "Project");

            migrationBuilder.CreateIndex(
                name: "ix_content_key_account_id_personal",
                table: "content_key",
                column: "account_id",
                unique: true,
                filter: "kind = 'Personal' AND retired_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_content_key_account_id_personal",
                table: "content_key");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "content_key");
        }
    }
}
