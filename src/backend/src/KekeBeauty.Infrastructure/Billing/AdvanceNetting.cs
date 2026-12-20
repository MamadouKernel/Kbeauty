using KekeBeauty.Modules.Billing.Domain;

namespace KekeBeauty.Infrastructure.Billing;

/// <summary>What one establishment payout nets and pays: the advances it absorbs, the credits it applies, and the amount it transfers.</summary>
public sealed record Settlement<TAdvance, TCredit>(IReadOnlyList<TAdvance> Netted, IReadOnlyList<TCredit> Applied, decimal Amount);

/// <summary>
/// The netting of collaborator advances against an establishment payout, and the credits paid back to it, as pure rules (no database, no clock).
/// Only a confirmed (Succeeded) advance is netted: a Pending one is still in flight and is not deducted. An advance is open while no payout
/// has consumed it. Netting links the advances it absorbs to the payout that deducts them; a refused payout releases exactly those.
/// </summary>
public static class AdvanceNetting
{
    /// <summary>The confirmed advances one gross absorbs, oldest first. Pending, failed and already-linked advances are never among them.</summary>
    public static IReadOnlyList<T> ToNet<T>(decimal gross, IEnumerable<T> advances, Func<T, PayoutStatus> statusOf, Func<T, decimal> amountOf, Func<T, Guid?> settledAgainstOf)
    {
        var open = advances.Where(a => statusOf(a) == PayoutStatus.Succeeded && settledAgainstOf(a) is null).ToList();
        return open.Take(PayoutRules.NettedCount(gross, open.Select(amountOf).ToList())).ToList();
    }

    /// <summary>
    /// The amount a payout transfers: the gross, less the confirmed advances it absorbs, plus the unconsumed credits it pays.
    /// The balance shown and the transfer both call this, so the amount shown is the amount transferred.
    /// </summary>
    public static Settlement<TAdvance, TCredit> Settle<TAdvance, TCredit>(
        decimal gross,
        IEnumerable<TAdvance> advances,
        Func<TAdvance, PayoutStatus> statusOf,
        Func<TAdvance, decimal> amountOf,
        Func<TAdvance, Guid?> settledAgainstOf,
        IEnumerable<TCredit> credits,
        Func<TCredit, decimal> creditOf,
        Func<TCredit, Guid?> consumedByOf)
    {
        var netted = ToNet(gross, advances, statusOf, amountOf, settledAgainstOf);
        var applied = credits.Where(c => consumedByOf(c) is null).ToList();
        return new Settlement<TAdvance, TCredit>(netted, applied, gross - netted.Sum(amountOf) + applied.Sum(creditOf));
    }

    /// <summary>The advances a refused transfer had consumed: only those linked to it, which become open again.</summary>
    public static IReadOnlyList<T> ToRelease<T>(IEnumerable<T> advances, Func<T, Guid?> settledAgainstOf, Guid refusedTransferId) =>
        advances.Where(a => settledAgainstOf(a) == refusedTransferId).ToList();

    /// <summary>
    /// A refused advance owes its establishment a credit only if the establishment payout that netted it had succeeded (so the debit stuck),
    /// and only once: when no credit exists for it yet.
    /// </summary>
    public static bool CreditOwed(PayoutStatus advanceStatus, Guid? debitedPayoutId, PayoutStatus? debitedPayoutStatus, bool alreadyCredited) =>
        advanceStatus == PayoutStatus.Failed && debitedPayoutId is not null && debitedPayoutStatus == PayoutStatus.Succeeded && !alreadyCredited;
}
