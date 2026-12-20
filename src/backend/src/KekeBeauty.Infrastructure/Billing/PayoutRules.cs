using KekeBeauty.Modules.Billing.Domain;

namespace KekeBeauty.Infrastructure.Billing;

/// <summary>One transfer of a payout chain, newest first in the lists the rules receive.</summary>
public sealed record PayoutAttempt(PayoutStatus Status, DateTimeOffset At);

/// <summary>The rules of the automatic payouts, as the daily run applies them: what is payable, what is worth a transfer, when a retry is due.</summary>
public sealed record AutomaticPolicy(DateTimeOffset EndedBefore, decimal Minimum);

public enum RefundRoute
{
    /// <summary>The operator and the phone are known: the money goes back at once.</summary>
    Transfer,

    /// <summary>The operator is known but no phone is: retried later, from the phone found meanwhile.</summary>
    RetryLater,

    /// <summary>Card or unknown method: only an admin can refund it.</summary>
    ManualOnly,
}

/// <summary>Pure rules of the automatic money flows (no database, no clock): every threshold of the daily run lives here.</summary>
public static class PayoutRules
{
    /// <summary>Time zone of the daily run and of the operations day.</summary>
    public const string TimeZoneId = "Africa/Abidjan";

    /// <summary>Transfers tried for one payout chain, the first one included. After the last failure nothing more is tried automatically.</summary>
    public const int MaxAttempts = 4;

    /// <summary>Wait after the 1st, 2nd and 3rd failed attempt. There is no wait after the 4th: the chain stops.</summary>
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromHours(1), TimeSpan.FromHours(4), TimeSpan.FromHours(24)];

    public static TimeSpan? DelayAfter(int failures) =>
        failures >= 1 && failures < MaxAttempts ? RetryDelays[failures - 1] : null;

    public static AutomaticPolicy Automatic(decimal minimum, int retentionHours, DateTimeOffset now) =>
        new(now - TimeSpan.FromHours(retentionHours), minimum);

    /// <summary>A payment becomes payable once the appointment's end is at least the retention window in the past.</summary>
    public static bool IsPayableAt(DateTimeOffset appointmentEndsAt, DateTimeOffset now, TimeSpan retention) =>
        appointmentEndsAt <= now - retention;

    /// <summary>Below the minimum nothing is transferred: the balance carries over to the next run.</summary>
    public static bool MeetsMinimum(decimal amount, decimal minimum) => amount >= minimum;

    /// <summary>
    /// How many advances (oldest first) the gross amount absorbs: netting stops at the first advance larger than what remains.
    /// </summary>
    public static int NettedCount(decimal gross, IReadOnlyList<decimal> advancesOldestFirst)
    {
        var remaining = gross;
        var count = 0;
        foreach (var advance in advancesOldestFirst)
        {
            if (advance > remaining)
            {
                break;
            }

            remaining -= advance;
            count++;
        }

        return count;
    }

    /// <summary>Consecutive failed transfers at the head of the history (newest first). A transfer still pending is not a failure.</summary>
    public static int TrailingFailures(IReadOnlyList<PayoutAttempt> newestFirst) =>
        newestFirst.TakeWhile(a => a.Status == PayoutStatus.Failed).Count();

    /// <summary>True when an automatic attempt may be made now: no failure yet, or the back-off since the last failure has passed.</summary>
    public static bool IsDue(IReadOnlyList<PayoutAttempt> newestFirst, DateTimeOffset now)
    {
        if (newestFirst.Count == 0)
        {
            return true;
        }

        if (newestFirst[0].Status == PayoutStatus.Pending)
        {
            return false; // still at the operator: the maintenance job decides
        }

        var failures = TrailingFailures(newestFirst);
        if (failures == 0)
        {
            return true;
        }

        return DelayAfter(failures) is { } wait && now >= newestFirst[0].At + wait;
    }

    public static RefundRoute RefundRouteFor(bool hasOperator, bool hasPhone) =>
        !hasOperator ? RefundRoute.ManualOnly : hasPhone ? RefundRoute.Transfer : RefundRoute.RetryLater;

    /// <summary>The daily run fires once per calendar day in the operations time zone, from the configured hour on.</summary>
    public static bool ShouldRunDaily(DateTimeOffset now, int runHour, DateOnly? lastRunDay, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        return local.Hour >= runHour && lastRunDay != DateOnly.FromDateTime(local.DateTime);
    }
}
