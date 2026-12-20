using KekeBeauty.Modules.Identity.Domain;

namespace KekeBeauty.Modules.Identity.Application;

public enum InactivityAction
{
    None,
    Warn,
    Deactivate,
}

/// <summary>
/// What the inactivity job does with one account. Only plain clients are concerned: professionals and staff keep their
/// accounts (their salon, payouts and invoices have retention duties). A client with an appointment still to come is not
/// deactivated, so nobody loses a booking to this rule.
/// </summary>
public static class InactivityPolicy
{
    public static readonly TimeSpan WarnAfter = TimeSpan.FromDays(80);
    public static readonly TimeSpan DeactivateAfter = TimeSpan.FromDays(90);

    public static InactivityAction Decide(User user, DateTimeOffset now, bool hasUpcomingAppointment)
    {
        if (user.Status != UserStatus.Active || user.Roles is not [AppRoles.Client])
        {
            return InactivityAction.None;
        }

        var idle = now - (user.LastActivityAt ?? user.CreatedAt);
        if (idle < WarnAfter)
        {
            return InactivityAction.None;
        }

        if (idle >= DeactivateAfter && !hasUpcomingAppointment)
        {
            return InactivityAction.Deactivate;
        }

        return user.InactivityWarnedAt is null ? InactivityAction.Warn : InactivityAction.None;
    }
}
