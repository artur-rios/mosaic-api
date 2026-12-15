using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ArturRios.Mosaic.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "subscription",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    account_id = table.Column<long>(type: "bigint", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    plan = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    period = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    pays_with_pix = table.Column<bool>(type: "boolean", nullable: false),
                    paddle_subscription_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    paddle_customer_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    current_period_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    scheduled_plan = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    scheduled_period = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    first_paid_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    first_transaction_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    last_event_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_payment_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    paddle_cancel_pending = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscription", x => x.id);
                    table.ForeignKey(
                        name: "fk_subscription_account_account_id",
                        column: x => x.account_id,
                        principalTable: "account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_subscription_account_id",
                table: "subscription",
                column: "account_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_subscription_paddle_cancel_pending",
                table: "subscription",
                column: "paddle_cancel_pending",
                filter: "paddle_cancel_pending");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_paddle_subscription_id",
                table: "subscription",
                column: "paddle_subscription_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "subscription");
        }
    }
}
