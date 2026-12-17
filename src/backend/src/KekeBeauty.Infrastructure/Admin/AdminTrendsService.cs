using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Modules.Billing.Domain;
using KekeBeauty.Modules.Scheduling.Domain;
using Microsoft.EntityFrameworkCore;

namespace KekeBeauty.Infrastructure.Admin;

/// <summary>One day, or one month (its first day). The last point is the day or the month in progress.</summary>
public sealed record TrendPoint(DateOnly Start, int Bookings, decimal CompletedVolume, int NewUsers, decimal SubscriptionRevenue);

public sealed record AdminTrendsDto(string Period, string CurrencyCode, IReadOnlyList<TrendPoint> Points);

/// <summary>How the platform evolves, for the curves of the admin dashboard. Days are UTC days, which are those of Abidjan.</summary>
public sealed class AdminTrendsService(KekeBeautyDbContext db, TimeProvider time)
{
    public const string ByDay = "days";
    public const string ByMonth = "months";
    private const int Days = 30;
    private const int Months = 12;

    private sealed record DayValue(DateTime Day, int Count, decimal Amount);

    public async Task<AdminTrendsDto> GetAsync(string? period, CancellationToken ct)
    {
        var monthly = !string.Equals(period, ByDay, StringComparison.OrdinalIgnoreCase);
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var starts = monthly
            ? Enumerable.Range(0, Months).Select(i => new DateOnly(today.Year, today.Month, 1).AddMonths(i - Months + 1)).ToList()
            : Enumerable.Range(0, Days).Select(i => today.AddDays(i - Days + 1)).ToList();
        var from = At(starts[0]);
        var to = At(today.AddDays(1));

        // The database adds up each day (366 rows at most per measure); months are put together here.
        var bookings = await db.Appointments.AsNoTracking()
            .Where(a => !a.AwaitingPayment && a.CreatedAt >= from && a.CreatedAt < to)
            .GroupBy(a => a.CreatedAt.Date)
            .Select(g => new DayValue(g.Key, g.Count(), 0m)).ToListAsync(ct);
        var completed = await db.Appointments.AsNoTracking()
            .Where(a => a.Status == AppointmentStatus.Completed && a.StartsAt >= from && a.StartsAt < to)
            .GroupBy(a => a.StartsAt.Date)
            .Select(g => new DayValue(g.Key, 0, g.Sum(a => a.TotalPrice))).ToListAsync(ct);
        var users = await db.Users.AsNoTracking()
            .Where(u => u.DeletedAt == null && u.CreatedAt >= from && u.CreatedAt < to)
            .GroupBy(u => u.CreatedAt.Date)
            .Select(g => new DayValue(g.Key, g.Count(), 0m)).ToListAsync(ct);
        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Succeeded && p.CreatedAt >= from && p.CreatedAt < to)
            .GroupBy(p => p.CreatedAt.Date)
            .Select(g => new DayValue(g.Key, 0, g.Sum(p => p.Amount))).ToListAsync(ct);

        ILookup<DateOnly, DayValue> ByStart(List<DayValue> rows) => rows.ToLookup(r =>
            monthly ? new DateOnly(r.Day.Year, r.Day.Month, 1) : DateOnly.FromDateTime(r.Day));
        var (b, c, u, p) = (ByStart(bookings), ByStart(completed), ByStart(users), ByStart(payments));
        return new AdminTrendsDto(
            monthly ? ByMonth : ByDay,
            "XOF",
            starts.Select(s => new TrendPoint(s, b[s].Sum(x => x.Count), c[s].Sum(x => x.Amount), u[s].Sum(x => x.Count), p[s].Sum(x => x.Amount))).ToList());
    }

    private static DateTimeOffset At(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
