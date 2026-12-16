using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KekeBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BookingCredits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "reward_amount",
                schema: "scheduling",
                table: "loyalty_programs",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "at_booking",
                schema: "scheduling",
                table: "gift_card_redemptions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "returned_at",
                schema: "scheduling",
                table: "gift_card_redemptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "gift_card_amount",
                schema: "scheduling",
                table: "appointments",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "loyalty_discount",
                schema: "scheduling",
                table: "appointments",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateIndex(
                name: "ix_loyalty_transactions_appointment_id1",
                schema: "scheduling",
                table: "loyalty_transactions",
                column: "appointment_id",
                unique: true,
                filter: "kind = 'Refund'");

            migrationBuilder.CreateIndex(
                name: "ix_gift_card_redemptions_appointment_id",
                schema: "scheduling",
                table: "gift_card_redemptions",
                column: "appointment_id",
                filter: "at_booking AND returned_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_loyalty_transactions_appointment_id1",
                schema: "scheduling",
                table: "loyalty_transactions");

            migrationBuilder.DropIndex(
                name: "ix_gift_card_redemptions_appointment_id",
                schema: "scheduling",
                table: "gift_card_redemptions");

            migrationBuilder.DropColumn(
                name: "reward_amount",
                schema: "scheduling",
                table: "loyalty_programs");

            migrationBuilder.DropColumn(
                name: "at_booking",
                schema: "scheduling",
                table: "gift_card_redemptions");

            migrationBuilder.DropColumn(
                name: "returned_at",
                schema: "scheduling",
                table: "gift_card_redemptions");

            migrationBuilder.DropColumn(
                name: "gift_card_amount",
                schema: "scheduling",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "loyalty_discount",
                schema: "scheduling",
                table: "appointments");
        }
    }
}
