using System.Globalization;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Modules.Billing.Domain;
using KekeBeauty.Modules.Catalog.Domain;
using KekeBeauty.Modules.Scheduling.Domain;
using KekeBeauty.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KekeBeauty.Infrastructure.Billing;

/// <summary>Payable is what the next run transfers; it already includes the unconsumed <see cref="Credits"/> (corrections shown as their own line).</summary>
public sealed record BalanceDto(decimal Upcoming, decimal Payable, decimal PaidOut, string CurrencyCode, bool PayoutConfigured, string? PayoutOperator, string? PayoutAccountMasked, decimal Credits);

public sealed record PartnerPaymentDto(
    Guid Id,
    Guid AppointmentId,
    DateTimeOffset StartsAt,
    decimal Amount,
    decimal PlatformFee,
    decimal NetAmount,
    string Kind,
    string Status,
    string AppointmentStatus,
    DateTimeOffset? PaidAt,
    bool PaidOut);

public sealed record PayoutDto(Guid Id, Guid EstablishmentId, string EstablishmentName, decimal Amount, string CurrencyCode, string Operator, string AccountMasked, string Status, string? Error, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, decimal CreditAmount = 0);

public sealed record RefundDto(Guid Id, Guid AppointmentId, string EstablishmentName, decimal Amount, string CurrencyCode, string Status, string? Error, DateTimeOffset CreatedAt, DateTimeOffset? RefundedAt);

public sealed record PayoutRunReport(int Payouts, decimal Total, int Skipped);

public sealed record RefundReferenceInput(string? Reference);

public sealed record PaymentSettingsDto(string Mode, int DepositPercent, string? PayoutOperator, string? PayoutAccount, string? PayoutAccountName, bool PlatformEnabled);

public sealed record PartnerPaymentsView(BalanceDto Balance, IReadOnlyList<PartnerPaymentDto> Payments, IReadOnlyList<PayoutDto> Payouts);

public static class PayoutErrors
{
    public static readonly Error NothingToPay = new("payout.nothing_to_pay", "Aucun montant à reverser à cet établissement pour le moment.");
    public static readonly Error NoDestination = new("payout.no_destination", "L'établissement n'a pas renseigné son compte de paiement mobile.");
    public static readonly Error EstablishmentNotFound = new("establishment.not_found", "Établissement introuvable.");
    public static readonly Error GatewayRefused = new("payout.gateway_error", "Le transfert a été refusé ou le service de paiement est indisponible.");
    public static readonly Error BelowMinimum = new("payout.below_minimum", "Le montant est inférieur au minimum de reversement : il sera reporté à la prochaine exécution.");
    public static readonly Error Disabled = new("payout.disabled", "Les reversements sont désactivés (payouts.enabled = false) : aucun virement n'est effectué.");
}

/// <summary>
/// The money side for establishments: what is coming, what can be paid out, and the payouts themselves (mobile-money transfers started by
/// the admins). A payout covers the net amount of every paid appointment that has taken place; refunded ones never count.
/// </summary>
public sealed class PayoutService(
    KekeBeautyDbContext db,
    IPayoutGateway gateway,
    AppSettingsService appSettings,
    NotificationService notifications,
    TimeProvider time,
    ILogger<PayoutService> logger,
    PayoutSettingsService payoutSettings,
    PayoutAlerts alerts)
{
    private static readonly AppointmentStatus[] Held = [AppointmentStatus.Pending, AppointmentStatus.Confirmed, AppointmentStatus.RescheduleProposed];
    private static readonly AppointmentStatus[] Done = [AppointmentStatus.Completed, AppointmentStatus.NoShow];

    /// <summary>
    /// Online payments an establishment can be paid out for: those of appointments that took place, and the part kept from
    /// late-cancelled ones; never while a claim about the appointment is open (Keke Protect).
    /// </summary>
    /// <summary>Only the held-items report asks for the disputed ones; a payout never does (an open dispute is never paid, forced or not).</summary>
    private IQueryable<AppointmentPayment> Payable(DateTimeOffset? endedBefore = null, bool includeDisputed = false) =>
        from p in db.AppointmentPayments
        join a in db.Appointments on p.AppointmentId equals a.Id
        where p.PayoutId == null
              && (includeDisputed || !db.Disputes.Any(d => d.AppointmentId == a.Id && d.Status == DisputeStatus.Open))
              && (endedBefore == null || a.EndsAt <= endedBefore.Value) // automatic payouts: the retention window has passed
              && ((p.Status == AppointmentPaymentStatus.Paid && Done.Contains(a.Status))
                  || (p.RetainedNet != null && a.Status == AppointmentStatus.CancelledByClient
                      && (p.Status == AppointmentPaymentStatus.Paid || p.Status == AppointmentPaymentStatus.RefundPending
                          || p.Status == AppointmentPaymentStatus.Refunded || p.Status == AppointmentPaymentStatus.RefundFailed)))
        select p;

    // ───────── Partner settings ─────────

    public async Task<Result<PaymentSettingsDto>> GetSettingsAsync(Guid userId, Guid establishmentId, CancellationToken ct)
    {
        var e = await Partner.PartnerSupport.OwnedBy(db, userId, establishmentId).AsNoTracking().FirstOrDefaultAsync(ct);
        return e is null
            ? Result.Failure<PaymentSettingsDto>(Partner.PartnerErrors.NotFound)
            : Result.Success(new PaymentSettingsDto(e.PaymentMode.ToString(), e.DepositPercent, e.PayoutOperator, e.PayoutAccount, e.PayoutAccountName, await appSettings.IsEnabledAsync(AppSettingsService.AppointmentPaymentsKey, ct)));
    }

    public async Task<Result<PaymentSettingsDto>> UpdateSettingsAsync(Guid userId, Guid establishmentId, PaymentSettingsDto input, CancellationToken ct)
    {
        var e = await Partner.PartnerSupport.OwnedBy(db, userId, establishmentId).FirstOrDefaultAsync(ct);
        if (e is null)
        {
            return Result.Failure<PaymentSettingsDto>(Partner.PartnerErrors.NotFound);
        }

        if (!Enum.TryParse<EstablishmentPaymentMode>(input.Mode, ignoreCase: true, out var mode) || !Enum.IsDefined(mode))
        {
            return Result.Failure<PaymentSettingsDto>(SchedulingErrors.Invalid("Mode de paiement inconnu (None, Deposit ou Full)."));
        }

        if (input.DepositPercent is < 10 or > 100)
        {
            return Result.Failure<PaymentSettingsDto>(SchedulingErrors.Invalid("L’acompte doit représenter entre 10 et 100 % du prix."));
        }

        var account = PhoneNumbers.ToE164(input.PayoutAccount);
        var holder = input.PayoutAccountName?.Trim();
        if (mode != EstablishmentPaymentMode.None)
        {
            if (!e.BookingAllowed)
            {
                return Result.Failure<PaymentSettingsDto>(BillingErrors.FeatureRequired);
            }

            if (!PayoutOperators.IsKnown(input.PayoutOperator) || account is null || holder is not { Length: >= 2 and <= 100 })
            {
                return Result.Failure<PaymentSettingsDto>(SchedulingErrors.Invalid("Pour encaisser en ligne, indiquez l’opérateur, le numéro et le nom du titulaire du compte de paiement mobile."));
            }
        }

        e.PaymentMode = mode;
        e.DepositPercent = input.DepositPercent;
        e.PayoutOperator = PayoutOperators.IsKnown(input.PayoutOperator) ? input.PayoutOperator : null;
        e.PayoutAccount = account;
        e.PayoutAccountName = string.IsNullOrWhiteSpace(holder) ? null : holder;
        await db.SaveChangesAsync(ct);
        return Result.Success(new PaymentSettingsDto(e.PaymentMode.ToString(), e.DepositPercent, e.PayoutOperator, e.PayoutAccount, e.PayoutAccountName, await appSettings.IsEnabledAsync(AppSettingsService.AppointmentPaymentsKey, ct)));
    }

    public async Task<Result<PartnerPaymentsView>> ViewAsync(Guid userId, Guid establishmentId, CancellationToken ct)
    {
        if (!await Partner.PartnerSupport.OwnedBy(db, userId, establishmentId).AnyAsync(ct))
        {
            return Result.Failure<PartnerPaymentsView>(Partner.PartnerErrors.NotFound);
        }

        return Result.Success(new PartnerPaymentsView(
            await BalanceAsync(establishmentId, ct),
            await PaymentsAsync(establishmentId, ct),
            await PayoutsOfAsync(establishmentId, ct)));
    }

    // ───────── Partner view ─────────

    public async Task<BalanceDto> BalanceAsync(Guid establishmentId, CancellationToken ct, DateTimeOffset? endedBefore = null)
    {
        var establishment = await db.Establishments.AsNoTracking().Where(e => e.Id == establishmentId)
            .Select(e => new { e.PayoutOperator, e.PayoutAccount }).FirstOrDefaultAsync(ct);
        var paid = db.AppointmentPayments.AsNoTracking().Where(p => p.EstablishmentId == establishmentId && p.Status == AppointmentPaymentStatus.Paid);
        var upcoming = await (from p in paid
                              join a in db.Appointments on p.AppointmentId equals a.Id
                              where p.PayoutId == null && Held.Contains(a.Status)
                              select (decimal?)p.NetAmount).SumAsync(ct) ?? 0;
        var gross = await Payable(endedBefore).Where(p => p.EstablishmentId == establishmentId).SumAsync(p => (decimal?)(p.RetainedNet ?? p.NetAmount), ct) ?? 0;
        var settlement = await SettleAsync(establishmentId, gross, track: false, ct);
        var paidOut = await db.Payouts.AsNoTracking().Where(p => p.EstablishmentId == establishmentId && p.Status == PayoutStatus.Succeeded)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0;
        var configured = PayoutOperators.IsKnown(establishment?.PayoutOperator) && !string.IsNullOrWhiteSpace(establishment?.PayoutAccount);
        return new BalanceDto(upcoming, settlement.Amount, paidOut, "XOF", configured, establishment?.PayoutOperator, establishment?.PayoutAccount is { } account ? PhoneNumbers.Mask(account) : null,
            settlement.Applied.Sum(c => c.Amount));
    }

    public async Task<IReadOnlyList<PartnerPaymentDto>> PaymentsAsync(Guid establishmentId, CancellationToken ct) =>
        await (from p in db.AppointmentPayments.AsNoTracking()
               join a in db.Appointments.AsNoTracking() on p.AppointmentId equals a.Id
               where p.EstablishmentId == establishmentId && p.Status != AppointmentPaymentStatus.Awaiting && p.Status != AppointmentPaymentStatus.Expired
               orderby p.CreatedAt descending
               select new PartnerPaymentDto(p.Id, p.AppointmentId, a.StartsAt, p.Amount, p.PlatformFee, p.NetAmount, p.Kind.ToString(), p.Status.ToString(), a.Status.ToString(), p.PaidAt, p.PayoutId != null))
            .Take(100).ToListAsync(ct);

    public async Task<IReadOnlyList<PayoutDto>> PayoutsOfAsync(Guid establishmentId, CancellationToken ct) =>
        await ProjectAsync(db.Payouts.AsNoTracking().Where(p => p.EstablishmentId == establishmentId).OrderByDescending(p => p.CreatedAt).Take(50), ct);

    // ───────── Back-office ─────────

    public async Task<IReadOnlyList<PayoutDto>> AllPayoutsAsync(CancellationToken ct) =>
        await ProjectAsync(db.Payouts.AsNoTracking().OrderByDescending(p => p.CreatedAt).Take(100), ct);

    public async Task<IReadOnlyList<RefundDto>> RefundsAsync(CancellationToken ct) =>
        await (from p in db.AppointmentPayments.AsNoTracking()
               join e in db.Establishments.AsNoTracking() on p.EstablishmentId equals e.Id
               where p.Status == AppointmentPaymentStatus.RefundPending || p.Status == AppointmentPaymentStatus.RefundFailed || p.Status == AppointmentPaymentStatus.Refunded
               orderby p.CreatedAt descending
               select new RefundDto(p.Id, p.AppointmentId, e.Name, p.RefundAmount ?? p.Amount, p.CurrencyCode, p.Status.ToString(), p.RefundError, p.CreatedAt, p.RefundedAt))
            .Take(100).ToListAsync(ct);

    /// <summary>Pays one establishment what it is owed, by the same rules as the daily run (retention window, minimum, open disputes).</summary>
    public async Task<Result<PayoutDto>> PayAsync(AdminContext? admin, Guid establishmentId, CancellationToken ct)
    {
        var settings = await payoutSettings.GetAsync(ct);
        if (!settings.Enabled)
        {
            return Result.Failure<PayoutDto>(PayoutErrors.Disabled);
        }

        var policy = PayoutRules.Automatic(settings.MinimumAmount, settings.RetentionHours, time.GetUtcNow());
        return await PayCoreAsync(admin, establishmentId, policy, null, ct);
    }

    /// <summary>What <see cref="PayAsync"/> would transfer for one establishment now, under the daily-run rules. Writes nothing; the approval gate reads it.</summary>
    public async Task<decimal> ProjectedEstablishmentAmountAsync(Guid establishmentId, CancellationToken ct)
    {
        var settings = await payoutSettings.GetAsync(ct);
        var policy = PayoutRules.Automatic(settings.MinimumAmount, settings.RetentionHours, time.GetUtcNow());
        return await ProjectedAmountAsync(establishmentId, policy.EndedBefore, ct);
    }

    /// <summary>The total <see cref="RunManualAsync"/> would transfer, with or without the override. Writes nothing; the approval gate reads it.</summary>
    public async Task<decimal> ProjectedRunTotalAsync(ManualRunInput input, CancellationToken ct)
    {
        var (_, rules, forced) = await ManualRulesAsync(input, ct);
        decimal total = 0;
        foreach (var establishmentId in await DisputedOrPayableEstablishmentsAsync(ct))
        {
            total += await ProjectedAmountAsync(establishmentId, forced is null ? rules.EndedBefore : null, ct);
        }

        return total;
    }

    /// <summary>Whether the establishment has a complete payout destination (the check <see cref="PayAsync"/> makes before any claim).</summary>
    public async Task<Result> CheckDestinationAsync(Guid establishmentId, CancellationToken ct)
    {
        var establishment = await db.Establishments.AsNoTracking().FirstOrDefaultAsync(e => e.Id == establishmentId, ct);
        if (establishment is null)
        {
            return Result.Failure(PayoutErrors.EstablishmentNotFound);
        }

        return PayoutOperators.IsKnown(establishment.PayoutOperator) && !string.IsNullOrWhiteSpace(establishment.PayoutAccount) && !string.IsNullOrWhiteSpace(establishment.PayoutAccountName)
            ? Result.Success()
            : Result.Failure(PayoutErrors.NoDestination);
    }

    /// <summary>
    /// The SuperAdmin override of one manual run. <see cref="Overridden"/> is the policy the run would have applied: the forced payout
    /// pays past it, and the audit trail records which of its rules were overridden.
    /// </summary>
    private sealed record ForcedPayout(string Reason, AutomaticPolicy Overridden);

    private async Task<Result<PayoutDto>> PayCoreAsync(AdminContext? admin, Guid establishmentId, AutomaticPolicy? policy, ForcedPayout? forced, CancellationToken ct)
    {
        var establishment = await db.Establishments.AsNoTracking().FirstOrDefaultAsync(e => e.Id == establishmentId, ct);
        if (establishment is null)
        {
            return Result.Failure<PayoutDto>(PayoutErrors.EstablishmentNotFound);
        }

        if (!PayoutOperators.IsKnown(establishment.PayoutOperator) || string.IsNullOrWhiteSpace(establishment.PayoutAccount) || string.IsNullOrWhiteSpace(establishment.PayoutAccountName))
        {
            return Result.Failure<PayoutDto>(PayoutErrors.NoDestination);
        }

        // One money movement per establishment at a time: the claim and the netting below read the same balance.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EstablishmentLock.AcquireAsync(db, establishmentId, ct);
        var ids = await Payable(policy?.EndedBefore).Where(p => p.EstablishmentId == establishmentId).Select(p => p.Id).ToListAsync(ct);
        if (ids.Count == 0)
        {
            return Result.Failure<PayoutDto>(PayoutErrors.NothingToPay);
        }

        // Claim first, so two admins clicking at once can never pay the same appointment twice.
        var transactionId = "KP" + Guid.NewGuid().ToString("N")[..20].ToUpperInvariant();
        var payout = new Payout
        {
            EstablishmentId = establishmentId,
            Amount = 0,
            Operator = establishment.PayoutOperator!,
            Account = establishment.PayoutAccount!,
            AccountName = establishment.PayoutAccountName!,
            Provider = gateway.Provider,
            TransactionId = transactionId,
            CreatedBy = admin is { IsSystem: false } ? admin.ActorId : null,
            CreatedAt = time.GetUtcNow(),
        };
        var payoutId = payout.Id;
        var claimed = await db.AppointmentPayments
            .Where(p => ids.Contains(p.Id) && p.PayoutId == null && (p.Status == AppointmentPaymentStatus.Paid || p.RetainedNet != null))
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.PayoutId, (Guid?)payoutId), ct);
        if (claimed == 0)
        {
            return Result.Failure<PayoutDto>(PayoutErrors.NothingToPay);
        }

        var gross = await db.AppointmentPayments.Where(p => p.PayoutId == payoutId).SumAsync(p => p.RetainedNet ?? p.NetAmount, ct);

        // Confirmed commissions advanced to collaborators are deducted, and the credits owed back are paid: the same settlement the balance shows.
        var settlement = await SettleAsync(establishmentId, gross, track: true, ct);
        var amount = settlement.Amount;

        // Below the minimum nothing is kept: returning here disposes the transaction, which rolls the claim back and the balance carries over.
        // Nothing tracked has been changed yet, so no later save of this request can write the netting by accident.
        if (policy is { } automatic && !PayoutRules.MeetsMinimum(amount, automatic.Minimum))
        {
            return Result.Failure<PayoutDto>(PayoutErrors.BelowMinimum);
        }

        foreach (var advance in settlement.Netted)
        {
            advance.SettledAgainstPayoutId = payoutId;
        }

        // Consumed in this transaction: a refused transfer gives them back (ReleaseAsync), so each credit is paid by one payout only.
        var now = time.GetUtcNow();
        foreach (var credit in settlement.Applied)
        {
            credit.ConsumedByPayoutId = payoutId;
            credit.ConsumedAt = now;
        }

        payout.Amount = amount;
        payout.CreditAmount = settlement.Applied.Sum(c => c.Amount);
        db.Payouts.Add(payout);
        if (admin is not null)
        {
            Audit.Add(db, admin, time, "payout.create", "Payout", payoutId, new { establishmentId, amount, claimed });
        }

        if (forced is not null && admin is not null)
        {
            var overridden = await OverriddenAsync(db.AppointmentPayments.Where(p => ids.Contains(p.Id)), forced.Overridden, amount, ct);
            var appointmentIds = await db.AppointmentPayments.Where(p => ids.Contains(p.Id)).Select(p => p.AppointmentId).ToListAsync(ct);
            Audit.Add(db, admin, time, "payout.force", "Payout", payoutId, new
            {
                establishmentId,
                amount,
                reason = forced.Reason,
                rules = overridden.Select(ManualPayoutRules.Code).ToArray(),
                appointmentIds,
            });
        }

        if (amount <= 0)
        {
            // Everything was already advanced to collaborators: the books are settled, no transfer is needed.
            payout.Status = PayoutStatus.Succeeded;
            payout.CompletedAt = time.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result.Success(Map(payout, establishment.Name));
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        try
        {
            payout.ProviderReference = await gateway.SendAsync(
                new PayoutRequest(transactionId, payout.Operator, payout.AccountName, PhoneNumbers.ToE164(payout.Account)?.TrimStart('+') ?? payout.Account, amount, $"Reversement Keke Beauty — {establishment.Name}"), ct);
            await db.SaveChangesAsync(ct);
        }
        catch (PaymentGatewayException ex)
        {
            logger.LogWarning(ex, "Payout {Payout} to establishment {Establishment} was refused", payoutId, establishmentId);
            await ReleaseAsync(payout, ex.Message, ct);
            return Result.Failure<PayoutDto>(PayoutErrors.GatewayRefused);
        }
        catch (PayoutOutcomeUnknownException ex)
        {
            // It may have left: never released, so never sent twice. It stays pending until the operator is checked.
            logger.LogError(ex, "Payout {Payout} to establishment {Establishment}: no answer from the operator", payoutId, establishmentId);
            await alerts.RaiseAsync("Reversement sans réponse de l'opérateur",
                $"Le reversement {transactionId} de {amount:N0} XOF à « {establishment.Name} » est parti sans réponse lisible de WiniPayer. Vérifiez-le dans l'espace WiniPayer avant toute nouvelle tentative.", ct);
            return Result.Success(Map(payout, establishment.Name));
        }

        await CheckAsync(payout, establishment.Name, establishment.OwnerUserId, ct);
        return Result.Success(Map(payout, establishment.Name));
    }

    /// <summary>
    /// The back-office run: the same rules as the daily run (retention window, minimum, open disputes). It reports what was paid and what was held, and why.
    /// With <c>Force</c> (SuperAdmin only, reason required) the retention window and the minimum are overridden; open disputes never are.
    /// </summary>
    public async Task<Result<ManualPayoutRunReport>> RunManualAsync(AdminContext admin, ManualRunInput input, CancellationToken ct)
    {
        var refusal = ManualPayoutRules.ValidateForce(admin, input);
        if (refusal is not null)
        {
            return Result.Failure<ManualPayoutRunReport>(refusal);
        }

        var (settings, rules, forced) = await ManualRulesAsync(input, ct);
        if (!settings.Enabled)
        {
            return Result.Success(new ManualPayoutRunReport([], [], 0, ManualPayoutRules.DisabledNotice));
        }

        var paid = new List<PayoutDto>();
        var held = new List<HeldPayoutDto>();
        foreach (var establishmentId in await DisputedOrPayableEstablishmentsAsync(ct))
        {
            var result = await PayCoreAsync(admin, establishmentId, forced is null ? rules : null, forced, ct);
            if (result.IsSuccess)
            {
                paid.Add(result.Value);
            }
            else if (result.Error == PayoutErrors.NoDestination || result.Error == PayoutErrors.GatewayRefused)
            {
                held.Add(await FailedAsync(establishmentId, result.Error, ct));
            }

            held.AddRange(await HeldAsync(establishmentId, settings, rules, forced is null, ct));
        }

        return Result.Success(new ManualPayoutRunReport(paid, held, paid.Sum(p => p.Amount)));
    }

    /// <summary>What the manual run would pay, per establishment, and which held rules a forced run would override. Writes nothing.</summary>
    public async Task<Result<ManualPayoutPreview>> PreviewManualAsync(AdminContext admin, ManualRunInput input, CancellationToken ct)
    {
        var refusal = ManualPayoutRules.ValidateForce(admin, input);
        if (refusal is not null)
        {
            return Result.Failure<ManualPayoutPreview>(refusal);
        }

        var (settings, rules, forced) = await ManualRulesAsync(input, ct);
        var lines = new List<ManualPayoutPreviewLine>();
        var held = new List<HeldPayoutDto>();
        foreach (var establishmentId in await DisputedOrPayableEstablishmentsAsync(ct))
        {
            var name = await NameOfAsync(establishmentId, ct);
            var amount = await ProjectedAmountAsync(establishmentId, forced is null ? rules.EndedBefore : null, ct);
            var overridden = forced is null
                ? Array.Empty<string>()
                : (await OverriddenAsync(Payable(null).Where(p => p.EstablishmentId == establishmentId), rules, amount, ct)).Select(ManualPayoutRules.Code).ToArray();
            if (amount > 0)
            {
                lines.Add(new ManualPayoutPreviewLine(establishmentId, name, amount, overridden));
            }

            held.AddRange(await HeldAsync(establishmentId, settings, rules, forced is null, ct));
        }

        return Result.Success(new ManualPayoutPreview(lines, held, lines.Sum(l => l.Amount)));
    }

    /// <summary>The rules of the daily run, read from the back-office, and the override when the run is forced.</summary>
    private async Task<(PayoutSettingsDto Settings, AutomaticPolicy Rules, ForcedPayout? Forced)> ManualRulesAsync(ManualRunInput input, CancellationToken ct)
    {
        var settings = await payoutSettings.GetAsync(ct);
        var rules = PayoutRules.Automatic(settings.MinimumAmount, settings.RetentionHours, time.GetUtcNow());
        var forced = input.Force ? new ForcedPayout(AdminErrors.CleanReason(input.Reason)!, rules) : null;
        return (settings, rules, forced);
    }

    /// <summary>Establishments with an open or a payable payment: a payout is tried for each, and each one's held items are reported.</summary>
    private Task<List<Guid>> DisputedOrPayableEstablishmentsAsync(CancellationToken ct) =>
        Payable(null, includeDisputed: true).Select(p => p.EstablishmentId).Distinct().ToListAsync(ct);

    private async Task<string> NameOfAsync(Guid establishmentId, CancellationToken ct) =>
        await db.Establishments.AsNoTracking().Where(e => e.Id == establishmentId).Select(e => e.Name).FirstOrDefaultAsync(ct) ?? string.Empty;

    private async Task<HeldPayoutDto> FailedAsync(Guid establishmentId, Error error, CancellationToken ct) =>
        new(establishmentId, await NameOfAsync(establishmentId, ct), 0, error.Code, error.Message);

    /// <summary>
    /// What is left unpaid for one establishment and why. <paramref name="applyRules"/> is false for a forced run: retention and minimum are then
    /// overridden, so only the disputes are reported. The payable amount is the same one the payout computes, but read here without a claim.
    /// </summary>
    private async Task<List<HeldPayoutDto>> HeldAsync(Guid establishmentId, PayoutSettingsDto settings, AutomaticPolicy rules, bool applyRules, CancellationToken ct)
    {
        var held = new List<HeldPayoutDto>();
        var name = await NameOfAsync(establishmentId, ct);

        var disputed = await Payable(null, includeDisputed: true)
            .Where(p => p.EstablishmentId == establishmentId && db.Disputes.Any(d => d.AppointmentId == p.AppointmentId && d.Status == DisputeStatus.Open))
            .Select(p => p.RetainedNet ?? p.NetAmount).ToListAsync(ct);
        if (disputed.Count > 0)
        {
            held.Add(HeldItem(establishmentId, name, disputed.Sum(), HoldReason.OpenDispute, settings));
        }

        if (!applyRules)
        {
            return held;
        }

        var inWindow = await Payable(null)
            .Where(p => p.EstablishmentId == establishmentId && db.Appointments.Any(a => a.Id == p.AppointmentId && a.EndsAt > rules.EndedBefore))
            .Select(p => p.RetainedNet ?? p.NetAmount).ToListAsync(ct);
        if (inWindow.Count > 0)
        {
            held.Add(HeldItem(establishmentId, name, inWindow.Sum(), HoldReason.RetentionWindow, settings));
        }

        var eligible = await ProjectedAmountAsync(establishmentId, rules.EndedBefore, ct);
        if (eligible > 0 && !PayoutRules.MeetsMinimum(eligible, rules.Minimum))
        {
            held.Add(HeldItem(establishmentId, name, eligible, HoldReason.BelowMinimum, settings));
        }

        return held;
    }

    private static HeldPayoutDto HeldItem(Guid establishmentId, string name, decimal amount, HoldReason reason, PayoutSettingsDto settings) =>
        new(establishmentId, name, amount, ManualPayoutRules.Code(reason), ManualPayoutRules.Describe(reason, settings.RetentionHours, settings.MinimumAmount));

    /// <summary>The amount a payout would transfer for one establishment: its payable gross, less the commissions already advanced.</summary>
    private async Task<decimal> ProjectedAmountAsync(Guid establishmentId, DateTimeOffset? endedBefore, CancellationToken ct)
    {
        var gross = await Payable(endedBefore).Where(p => p.EstablishmentId == establishmentId).SumAsync(p => (decimal?)(p.RetainedNet ?? p.NetAmount), ct) ?? 0;
        return (await SettleAsync(establishmentId, gross, track: false, ct)).Amount;
    }

    /// <summary>
    /// Collaborator advances still open against the establishment: commissions not yet netted and not failed. Which of them a payout nets is
    /// decided by <see cref="AdvanceNetting"/> (only the Succeeded ones), so a Pending advance is never deducted.
    /// </summary>
    private IQueryable<CollaboratorPayout> OpenAdvances(Guid establishmentId) =>
        db.CollaboratorPayouts.Where(c => c.EstablishmentId == establishmentId
            && c.Status != PayoutStatus.Failed
            && c.SettledAgainstPayoutId == null && c.CommissionAmount > 0);

    private IQueryable<EstablishmentCredit> UnconsumedCredits(Guid establishmentId) =>
        db.EstablishmentCredits.Where(c => c.EstablishmentId == establishmentId && c.ConsumedByPayoutId == null);

    /// <summary>
    /// The settlement of a payout of <paramref name="gross"/>: the balance shown, the preview and the transfer all read it, so the amount
    /// shown is the amount transferred. <paramref name="track"/> is true only when the caller will change the netted advances and credits.
    /// </summary>
    private async Task<Settlement<CollaboratorPayout, EstablishmentCredit>> SettleAsync(Guid establishmentId, decimal gross, bool track, CancellationToken ct)
    {
        IQueryable<CollaboratorPayout> advances = OpenAdvances(establishmentId).OrderBy(c => c.CreatedAt);
        IQueryable<EstablishmentCredit> credits = UnconsumedCredits(establishmentId).OrderBy(c => c.CreatedAt);
        if (!track)
        {
            advances = advances.AsNoTracking();
            credits = credits.AsNoTracking();
        }

        return AdvanceNetting.Settle(gross,
            await advances.ToListAsync(ct), c => c.Status, c => c.CommissionAmount, c => c.SettledAgainstPayoutId,
            await credits.ToListAsync(ct), c => c.Amount, c => c.ConsumedByPayoutId);
    }

    /// <summary>The held rules a forced payout overrides, among those the items and the amount trip. A dispute is never among them.</summary>
    private async Task<List<HoldReason>> OverriddenAsync(IQueryable<AppointmentPayment> items, AutomaticPolicy rules, decimal amount, CancellationToken ct)
    {
        var reasons = new List<HoldReason>();
        if (await items.AnyAsync(p => db.Appointments.Any(a => a.Id == p.AppointmentId && a.EndsAt > rules.EndedBefore), ct))
        {
            reasons.Add(HoldReason.RetentionWindow);
        }

        if (amount > 0 && !PayoutRules.MeetsMinimum(amount, rules.Minimum))
        {
            reasons.Add(HoldReason.BelowMinimum);
        }

        return reasons.Where(ManualPayoutRules.IsOverridable).ToList();
    }

    /// <summary>Establishments with money past the retention window (the daily run and the approval pass both start from here).</summary>
    public async Task<IReadOnlyList<Guid>> DueEstablishmentIdsAsync(CancellationToken ct)
    {
        var settings = await payoutSettings.GetAsync(ct);
        var policy = PayoutRules.Automatic(settings.MinimumAmount, settings.RetentionHours, time.GetUtcNow());
        return await Payable(policy.EndedBefore).Select(p => p.EstablishmentId).Distinct().ToListAsync(ct);
    }

    /// <summary>
    /// The daily run: pays every establishment with money past the retention window, not in back-off, and at least the minimum.
    /// Idempotent: a paid appointment is claimed, so a second run in the same day finds nothing new to pay.
    /// </summary>
    public async Task<PayoutRunReport> RunDueAsync(CancellationToken ct)
    {
        var settings = await payoutSettings.GetAsync(ct);
        var policy = PayoutRules.Automatic(settings.MinimumAmount, settings.RetentionHours, time.GetUtcNow());
        var due = await DueEstablishmentIdsAsync(ct);

        int payouts = 0, skipped = 0;
        decimal total = 0;
        foreach (var establishmentId in due)
        {
            var attempts = await db.Payouts.AsNoTracking().Where(p => p.EstablishmentId == establishmentId)
                .OrderByDescending(p => p.CreatedAt).Take(PayoutRules.MaxAttempts)
                .Select(p => new PayoutAttempt(p.Status, p.CompletedAt ?? p.CreatedAt)).ToListAsync(ct);
            if (!PayoutRules.IsDue(attempts, time.GetUtcNow()))
            {
                skipped++;
                continue;
            }

            // A balance at or above the approval threshold is never paid by the daily run: it waits for a second admin (AD-E3).
            var projected = await ProjectedEstablishmentAmountAsync(establishmentId, ct);
            if (PayoutApprovalRules.RequiresApproval(projected, settings.ApprovalThreshold))
            {
                skipped++;
                continue;
            }

            var result = await PayCoreAsync(AdminContext.System, establishmentId, policy, null, ct);
            if (result.IsSuccess)
            {
                payouts++;
                total += result.Value.Amount;
            }
            else
            {
                skipped++;
            }
        }

        return new PayoutRunReport(payouts, total, skipped);
    }

    /// <summary>One pass of the maintenance job: reads the state of payouts still pending at the operator.</summary>
    public async Task<int> CheckPendingAsync(CancellationToken ct)
    {
        var pending = await db.Payouts.Where(p => p.Status == PayoutStatus.Pending).OrderBy(p => p.CreatedAt).Take(100).ToListAsync(ct);
        foreach (var payout in pending)
        {
            var info = await db.Establishments.AsNoTracking().Where(e => e.Id == payout.EstablishmentId).Select(e => new { e.Name, e.OwnerUserId }).FirstOrDefaultAsync(ct);
            await CheckAsync(payout, info?.Name ?? string.Empty, info?.OwnerUserId, ct);
        }

        return pending.Count;
    }

    private async Task CheckAsync(Payout payout, string establishmentName, Guid? ownerId, CancellationToken ct)
    {
        if (payout.Status != PayoutStatus.Pending)
        {
            return;
        }

        PayoutVerification verification;
        try
        {
            verification = await gateway.VerifyAsync(payout.TransactionId, payout.ProviderReference, ct);
        }
        catch (PaymentGatewayException)
        {
            return;
        }

        if (verification.State == PayoutState.Succeeded)
        {
            payout.Status = PayoutStatus.Succeeded;
            payout.CompletedAt = time.GetUtcNow();
            await db.SaveChangesAsync(ct);

            // Advances netted by this payout that were refused while it was still in flight: the debit stuck, so the credit is owed now.
            foreach (var advance in await db.CollaboratorPayouts.Where(c => c.SettledAgainstPayoutId == payout.Id && c.Status == PayoutStatus.Failed).ToListAsync(ct))
            {
                await EstablishmentCredits.RecordRefusedAsync(db, time, advance, ct);
            }

            await db.SaveChangesAsync(ct);
            if (ownerId is { } owner)
            {
                var amount = $"{payout.Amount.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ')} {payout.CurrencyCode}";
                var variables = new Dictionary<string, string> { ["etablissement"] = establishmentName, ["montant"] = amount, ["facture"] = string.Empty, ["echeance"] = string.Empty, ["jours"] = string.Empty };
                await notifications.NotifyAsync(owner, "billing.payout_sent", "Reversement effectué",
                    $"Un reversement de {amount} pour « {establishmentName} » a été envoyé sur votre compte de paiement mobile.", null, ct, variables);
            }
        }
        else if (verification.State == PayoutState.Failed)
        {
            await ReleaseAsync(payout, "Le transfert a été refusé par l'opérateur.", ct);
        }
    }

    /// <summary>
    /// A payout that failed gives its appointments back, so that the next payout includes them, and releases exactly the collaborator
    /// advances it had netted (the ones linked to it). Called only on a refusal: a succeeded payout keeps its advances consumed.
    /// </summary>
    private async Task ReleaseAsync(Payout payout, string error, CancellationToken ct)
    {
        payout.Status = PayoutStatus.Failed;
        payout.Error = error.Length > 500 ? error[..500] : error;
        payout.CompletedAt = time.GetUtcNow();
        await db.AppointmentPayments.Where(p => p.PayoutId == payout.Id).ExecuteUpdateAsync(set => set.SetProperty(p => p.PayoutId, (Guid?)null), ct);
        var linked = await db.CollaboratorPayouts.Where(c => c.SettledAgainstPayoutId == payout.Id).ToListAsync(ct);
        foreach (var advance in AdvanceNetting.ToRelease(linked, a => a.SettledAgainstPayoutId, payout.Id))
        {
            advance.SettledAgainstPayoutId = null;
        }

        // The credits this transfer was to pay are owed again, for the next payout.
        await db.EstablishmentCredits.Where(c => c.ConsumedByPayoutId == payout.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.ConsumedByPayoutId, (Guid?)null).SetProperty(c => c.ConsumedAt, (DateTimeOffset?)null), ct);

        await db.SaveChangesAsync(ct);
        await AlertIfExhaustedAsync(payout, ct);
    }

    /// <summary>The last automatic attempt failed: operations are told once, when the failure count reaches the limit.</summary>
    private async Task AlertIfExhaustedAsync(Payout payout, CancellationToken ct)
    {
        var recent = await db.Payouts.AsNoTracking().Where(p => p.EstablishmentId == payout.EstablishmentId)
            .OrderByDescending(p => p.CreatedAt).Take(PayoutRules.MaxAttempts + 1)
            .Select(p => new PayoutAttempt(p.Status, p.CompletedAt ?? p.CreatedAt)).ToListAsync(ct);
        if (PayoutRules.TrailingFailures(recent) != PayoutRules.MaxAttempts)
        {
            return;
        }

        await alerts.RaiseAsync(
            "Reversement en échec",
            $"Le reversement de {payout.Amount:N0} {payout.CurrencyCode} à l'établissement {payout.EstablishmentId} a échoué {PayoutRules.MaxAttempts} fois de suite. " +
            $"Les tentatives automatiques sont arrêtées : vérifiez le compte de paiement puis relancez depuis le back-office. Dernière erreur : {payout.Error}",
            ct);
    }

    private async Task<IReadOnlyList<PayoutDto>> ProjectAsync(IQueryable<Payout> query, CancellationToken ct)
    {
        var rows = await query.ToListAsync(ct);
        var ids = rows.Select(r => r.EstablishmentId).Distinct().ToList();
        var names = await db.Establishments.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Name, ct);
        return rows.Select(r => Map(r, names.GetValueOrDefault(r.EstablishmentId, string.Empty))).ToList();
    }

    private static PayoutDto Map(Payout p, string establishmentName) =>
        new(p.Id, p.EstablishmentId, establishmentName, p.Amount, p.CurrencyCode, p.Operator, PhoneNumbers.Mask(p.Account), p.Status.ToString(), p.Error, p.CreatedAt, p.CompletedAt, p.CreditAmount);
}
