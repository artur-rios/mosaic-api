using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ArturRios.Mosaic.Data.Migrations
{
    /// <inheritdoc />
    public partial class MoveBillingToMoneta : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Paddle is gone, nothing of it migrated: a paid subscription is now the payment provider's, whichever it is.
            migrationBuilder.Sql("UPDATE subscription SET source = 'Paid' WHERE source = 'Paddle';");

            migrationBuilder.DropTable(
                name: "paddle_notification");

            migrationBuilder.DropIndex(
                name: "ix_subscription_paddle_cancel_pending",
                table: "subscription");

            migrationBuilder.DropColumn(
                name: "first_paid_at",
                table: "subscription");

            migrationBuilder.DropColumn(
                name: "first_transaction_id",
                table: "subscription");

            migrationBuilder.DropColumn(
                name: "last_payment_at",
                table: "subscription");

            migrationBuilder.DropColumn(
                name: "paddle_cancel_pending",
                table: "subscription");

            migrationBuilder.DropColumn(
                name: "pays_with_pix",
                table: "subscription");

            migrationBuilder.DropColumn(
                name: "scheduled_sent_at",
                table: "subscription");

            migrationBuilder.RenameColumn(
                name: "paddle_subscription_id",
                table: "subscription",
                newName: "provider_subscription_id");

            migrationBuilder.RenameColumn(
                name: "paddle_customer_id",
                table: "subscription",
                newName: "provider_customer_id");

            migrationBuilder.RenameIndex(
                name: "ix_subscription_paddle_subscription_id",
                table: "subscription",
                newName: "ix_subscription_provider_subscription_id");

            migrationBuilder.CreateTable(
                name: "billing_event",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    event_id = table.Column<string>(type: "text", nullable: false),
                    event_type = table.Column<string>(type: "text", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_billing_event", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_billing_event_event_id",
                table: "billing_event",
                column: "event_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE subscription SET source = 'Paddle' WHERE source = 'Paid';");
            // The status before had no unpaid subscription: the nearest it knew, one whose payment is being retried.
            migrationBuilder.Sql("UPDATE subscription SET status = 'PastDue' WHERE status = 'Unpaid';");

            migrationBuilder.DropTable(
                name: "billing_event");

            migrationBuilder.RenameColumn(
                name: "provider_subscription_id",
                table: "subscription",
                newName: "paddle_subscription_id");

            migrationBuilder.RenameColumn(
                name: "provider_customer_id",
                table: "subscription",
                newName: "paddle_customer_id");

            migrationBuilder.RenameIndex(
                name: "ix_subscription_provider_subscription_id",
                table: "subscription",
                newName: "ix_subscription_paddle_subscription_id");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "first_paid_at",
                table: "subscription",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "first_transaction_id",
                table: "subscription",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_payment_at",
                table: "subscription",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "paddle_cancel_pending",
                table: "subscription",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "pays_with_pix",
                table: "subscription",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "scheduled_sent_at",
                table: "subscription",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "paddle_notification",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    event_type = table.Column<string>(type: "text", nullable: false),
                    notification_id = table.Column<string>(type: "text", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_paddle_notification", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_subscription_paddle_cancel_pending",
                table: "subscription",
                column: "paddle_cancel_pending",
                filter: "paddle_cancel_pending");

            migrationBuilder.CreateIndex(
                name: "ix_paddle_notification_notification_id",
                table: "paddle_notification",
                column: "notification_id",
                unique: true);
        }
    }
}
