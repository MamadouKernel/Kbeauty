using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Modules.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace KekeBeauty.Infrastructure.Billing;

/// <summary>Records the credit owed for a refused advance that an establishment payout had netted. The caller saves.</summary>
public static class EstablishmentCredits
{
    /// <summary>The line shown to the establishment, in its balance and in the payout that pays it.</summary>
    public const string RefusedAdvanceReason = "Avance refusée après le reversement";

    public static async Task RecordRefusedAsync(KekeBeautyDbContext db, TimeProvider time, CollaboratorPayout advance, CancellationToken ct)
    {
        var debitedStatus = advance.SettledAgainstPayoutId is { } payoutId
            ? await db.Payouts.AsNoTracking().Where(p => p.Id == payoutId).Select(p => (PayoutStatus?)p.Status).FirstOrDefaultAsync(ct)
            : null;
        var alreadyCredited = await db.EstablishmentCredits.AnyAsync(c => c.CollaboratorPayoutId == advance.Id, ct);
        if (!AdvanceNetting.CreditOwed(advance.Status, advance.SettledAgainstPayoutId, debitedStatus, alreadyCredited))
        {
            return;
        }

        var credit = new EstablishmentCredit
        {
            EstablishmentId = advance.EstablishmentId,
            Amount = advance.CommissionAmount,
            Reason = RefusedAdvanceReason,
            CollaboratorPayoutId = advance.Id,
            DebitedPayoutId = advance.SettledAgainstPayoutId!.Value,
            CreatedAt = time.GetUtcNow(),
        };
        db.EstablishmentCredits.Add(credit);
        Audit.Add(db, AdminContext.System, time, "establishment_credit.create", "EstablishmentCredit", credit.Id, new
        {
            establishmentId = credit.EstablishmentId,
            amount = credit.Amount,
            advanceId = credit.CollaboratorPayoutId,
            payoutId = credit.DebitedPayoutId,
            reason = credit.Reason,
        });
    }
}
