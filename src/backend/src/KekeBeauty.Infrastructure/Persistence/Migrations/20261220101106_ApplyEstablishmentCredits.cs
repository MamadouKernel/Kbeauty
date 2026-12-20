using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KekeBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ApplyEstablishmentCredits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "credit_amount",
                schema: "billing",
                table: "payouts",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "establishment_credits",
                schema: "billing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    establishment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    collaborator_payout_id = table.Column<Guid>(type: "uuid", nullable: false),
                    debited_payout_id = table.Column<Guid>(type: "uuid", nullable: false),
                    consumed_by_payout_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_establishment_credits", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_establishment_credits_collaborator_payout_id",
                schema: "billing",
                table: "establishment_credits",
                column: "collaborator_payout_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_establishment_credits_establishment_id_consumed_by_payout_id",
                schema: "billing",
                table: "establishment_credits",
                columns: new[] { "establishment_id", "consumed_by_payout_id" });

            // Backfill: advances refused after an establishment payout had netted them (Pending advances were netted before this change).
            // One credit per such advance (unique collaborator_payout_id), each with its audit row, both written once here. The system actor is Guid.Empty.
            migrationBuilder.Sql("""
                WITH created AS (
                    INSERT INTO billing.establishment_credits (id, establishment_id, amount, reason, collaborator_payout_id, debited_payout_id, created_at)
                    SELECT gen_random_uuid(), c.establishment_id, c.commission_amount, 'Avance refusée après le reversement', c.id, c.settled_against_payout_id, now()
                    FROM billing.collaborator_payouts c
                    JOIN billing.payouts p ON p.id = c.settled_against_payout_id
                    WHERE c.status = 'Failed' AND p.status = 'Succeeded'
                      AND NOT EXISTS (SELECT 1 FROM billing.establishment_credits x WHERE x.collaborator_payout_id = c.id)
                    RETURNING id, establishment_id, amount, collaborator_payout_id, debited_payout_id, reason
                )
                INSERT INTO admin.audit_logs (id, actor_user_id, action, entity_type, entity_id, data, ip, at)
                SELECT gen_random_uuid(), '00000000-0000-0000-0000-000000000000', 'establishment_credit.create', 'EstablishmentCredit', id,
                       json_build_object('establishmentId', establishment_id, 'amount', amount, 'advanceId', collaborator_payout_id,
                                         'payoutId', debited_payout_id, 'reason', reason)::jsonb,
                       NULL, now()
                FROM created;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "establishment_credits",
                schema: "billing");

            migrationBuilder.DropColumn(
                name: "credit_amount",
                schema: "billing",
                table: "payouts");
        }
    }
}
