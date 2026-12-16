using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Modules.Scheduling.Domain;
using KekeBeauty.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace KekeBeauty.Infrastructure.Growth;

/// <summary>What a client uses on one booking: a loyalty reward (lowers the price) and/or a gift card (pays part of it).</summary>
public sealed record BookingCredits(decimal LoyaltyDiscount, int LoyaltyPoints, string? RewardNote, Guid? GiftCardId, decimal GiftCardAmount)
{
    public static readonly BookingCredits None = new(0, 0, null, null, 0);
}

/// <summary>
/// Loyalty rewards and gift cards used while booking online. They are spent in the same transaction as the appointment, and given
/// back once if it ends before taking place (cancelled, refused or expired). A no-show spends them, like an online payment.
/// </summary>
public sealed class BookingCreditService(KekeBeautyDbContext db, LoyaltyService loyalty, TimeProvider time)
{
    private const int ReturnBatch = 200;

    /// <summary>A card given back close to its expiry stays usable for at least this long.</summary>
    private static readonly TimeSpan MinimumValidityAfterReturn = TimeSpan.FromDays(30);

    private static readonly AppointmentStatus[] DidNotTakePlace =
        [AppointmentStatus.CancelledByClient, AppointmentStatus.CancelledByEstablishment, AppointmentStatus.Rejected, AppointmentStatus.Expired];

    private static readonly Error RewardNotUsable = new("loyalty.not_usable", "La récompense de cet établissement s'utilise sur place : demandez-la lors de votre visite.");
    private static readonly Error NothingToPay = SchedulingErrors.Invalid("Il n'y a plus rien à payer : la récompense ou la carte cadeau n'est pas nécessaire.");

    /// <summary>Checks what the client asks to use and what it is worth on this price. Nothing is spent.</summary>
    public async Task<Result<BookingCredits>> PlanAsync(Guid clientId, Guid establishmentId, decimal price, bool useReward, string? giftCardCode, CancellationToken ct)
    {
        var credits = BookingCredits.None;
        if (useReward)
        {
            var planned = await PlanRewardAsync(clientId, establishmentId, price, ct);
            if (planned.IsFailure)
            {
                return planned;
            }

            credits = planned.Value;
        }

        return string.IsNullOrWhiteSpace(giftCardCode)
            ? Result.Success(credits)
            : await PlanCardAsync(clientId, establishmentId, price - credits.LoyaltyDiscount, giftCardCode, credits, ct);
    }

    private async Task<Result<BookingCredits>> PlanRewardAsync(Guid clientId, Guid establishmentId, decimal price, CancellationToken ct)
    {
        var program = await db.LoyaltyPrograms.AsNoTracking().FirstOrDefaultAsync(p => p.EstablishmentId == establishmentId && p.IsActive, ct);
        if (program is null)
        {
            return Result.Failure<BookingCredits>(LoyaltyService.NoProgram);
        }

        if (program.RewardAmount is not { } worth)
        {
            return Result.Failure<BookingCredits>(RewardNotUsable);
        }

        if (price <= 0)
        {
            return Result.Failure<BookingCredits>(NothingToPay);
        }

        await loyalty.SyncAsync(establishmentId, clientId, ct);
        return await loyalty.PointsAsync(establishmentId, clientId, ct) < program.RewardThreshold
            ? Result.Failure<BookingCredits>(LoyaltyService.NotEnoughPointsToBook)
            : Result.Success(new BookingCredits(Math.Min(worth, price), program.RewardThreshold, program.RewardDescription, null, 0));
    }

    private async Task<Result<BookingCredits>> PlanCardAsync(Guid clientId, Guid establishmentId, decimal due, string rawCode, BookingCredits credits, CancellationToken ct)
    {
        // A card of another establishment is answered like an unknown one: the code tells nothing more.
        var code = GiftCardService.NormalizeCode(rawCode);
        var card = code is null ? null : await db.GiftCards.AsNoTracking().FirstOrDefaultAsync(g => g.Code == code && g.EstablishmentId == establishmentId, ct);
        if (card is null)
        {
            return Result.Failure<BookingCredits>(GiftCardService.NotFound);
        }

        if (card.HolderUserId is { } holder && holder != clientId)
        {
            return Result.Failure<BookingCredits>(GiftCardService.AlreadyClaimed);
        }

        if (card.Status != GiftCardStatus.Active || card.ExpiresAt <= time.GetUtcNow())
        {
            return Result.Failure<BookingCredits>(GiftCardService.NotUsable);
        }

        if (card.Balance <= 0)
        {
            return Result.Failure<BookingCredits>(GiftCardService.InsufficientBalance);
        }

        return due <= 0
            ? Result.Failure<BookingCredits>(NothingToPay)
            : Result.Success(credits with { GiftCardId = card.Id, GiftCardAmount = Math.Min(card.Balance, due) });
    }

    /// <summary>
    /// Spends the credits on the appointment being created. The caller owns the transaction, saves, and rolls everything back on an
    /// error: the points or the balance may have been used by another booking since <see cref="PlanAsync"/>.
    /// </summary>
    public async Task<Result> SpendAsync(Appointment appointment, Guid clientId, BookingCredits credits, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (credits.LoyaltyPoints > 0)
        {
            await loyalty.LockCardAsync(appointment.EstablishmentId, clientId, ct);
            if (await loyalty.PointsAsync(appointment.EstablishmentId, clientId, ct) < credits.LoyaltyPoints)
            {
                return Result.Failure(LoyaltyService.NotEnoughPointsToBook);
            }

            appointment.LoyaltyDiscount = credits.LoyaltyDiscount;
            db.LoyaltyTransactions.Add(new LoyaltyTransaction
            {
                EstablishmentId = appointment.EstablishmentId,
                ClientUserId = clientId,
                Kind = LoyaltyTransactionKind.Redeem,
                Points = -credits.LoyaltyPoints,
                AppointmentId = appointment.Id,
                Note = credits.RewardNote,
                CreatedByUserId = clientId,
                CreatedAt = now,
            });
        }

        if (credits.GiftCardId is not { } cardId)
        {
            return Result.Success();
        }

        // Atomic: two bookings with the same card can never take more than it holds. The card joins the client's account.
        var debited = await db.GiftCards
            .Where(g => g.Id == cardId && g.Status == GiftCardStatus.Active && g.ExpiresAt > now && g.Balance >= credits.GiftCardAmount
                && (g.HolderUserId == null || g.HolderUserId == clientId))
            .ExecuteUpdateAsync(set => set
                .SetProperty(g => g.Balance, g => g.Balance - credits.GiftCardAmount)
                .SetProperty(g => g.HolderUserId, clientId), ct);
        if (debited == 0)
        {
            return Result.Failure(GiftCardService.InsufficientBalance);
        }

        appointment.GiftCardAmount = credits.GiftCardAmount;
        db.GiftCardRedemptions.Add(new GiftCardRedemption
        {
            GiftCardId = cardId,
            Amount = credits.GiftCardAmount,
            AppointmentId = appointment.Id,
            AtBooking = true,
            CreatedByUserId = clientId,
            CreatedAt = now,
        });
        return Result.Success();
    }

    /// <summary>
    /// Gives back what was spent on bookings that did not take place: one appointment right after its change, or all of them from the
    /// maintenance job, which catches up after a crash. Safe to repeat and to run concurrently.
    /// </summary>
    public async Task ReturnAsync(Guid? appointmentId, CancellationToken ct)
    {
        await ReturnPointsAsync(appointmentId, ct);
        await ReturnCardsAsync(appointmentId, ct);
    }

    private async Task ReturnPointsAsync(Guid? appointmentId, CancellationToken ct)
    {
        var due = await (
            from t in db.LoyaltyTransactions.AsNoTracking()
            join a in db.Appointments.AsNoTracking() on t.AppointmentId equals a.Id
            where t.Kind == LoyaltyTransactionKind.Redeem && DidNotTakePlace.Contains(a.Status) && (appointmentId == null || a.Id == appointmentId)
                && !db.LoyaltyTransactions.Any(r => r.AppointmentId == a.Id && r.Kind == LoyaltyTransactionKind.Refund)
            orderby t.CreatedAt
            select t).Take(ReturnBatch).ToListAsync(ct);
        foreach (var spent in due)
        {
            db.LoyaltyTransactions.Add(new LoyaltyTransaction
            {
                EstablishmentId = spent.EstablishmentId,
                ClientUserId = spent.ClientUserId,
                Kind = LoyaltyTransactionKind.Refund,
                Points = -spent.Points,
                AppointmentId = spent.AppointmentId,
                Note = "Réservation sans suite : points rendus",
                CreatedAt = time.GetUtcNow(),
            });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Given back meanwhile by another pass: the unique index keeps a single refund.
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task ReturnCardsAsync(Guid? appointmentId, CancellationToken ct)
    {
        var due = await (
            from r in db.GiftCardRedemptions.AsNoTracking()
            join a in db.Appointments.AsNoTracking() on r.AppointmentId equals a.Id
            where r.AtBooking && r.ReturnedAt == null && DidNotTakePlace.Contains(a.Status) && (appointmentId == null || a.Id == appointmentId)
            orderby r.CreatedAt
            select new { r.Id, r.GiftCardId, r.Amount }).Take(ReturnBatch).ToListAsync(ct);
        foreach (var spent in due)
        {
            var now = time.GetUtcNow();
            var earliestExpiry = now + MinimumValidityAfterReturn;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var claimed = await db.GiftCardRedemptions.Where(r => r.Id == spent.Id && r.ReturnedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.ReturnedAt, now), ct);
            if (claimed == 1)
            {
                await db.GiftCards.Where(g => g.Id == spent.GiftCardId).ExecuteUpdateAsync(set => set
                    .SetProperty(g => g.Balance, g => g.Balance + spent.Amount)
                    .SetProperty(g => g.ExpiresAt, g => g.ExpiresAt < earliestExpiry ? earliestExpiry : g.ExpiresAt), ct);
            }

            await transaction.CommitAsync(ct);
        }
    }
}
