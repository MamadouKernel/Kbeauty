using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Modules.Identity.Application;
using KekeBeauty.Modules.Identity.Domain;
using KekeBeauty.Modules.Scheduling.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KekeBeauty.Infrastructure.Identity;

/// <summary>
/// Warns and then deactivates client accounts that have not signed in for a long time (see <see cref="InactivityPolicy"/>).
/// Deactivation is reversible: the account comes back at its next sign-in with the right password. Runs daily; every step is
/// idempotent, and the notice is saved before it is sent so that a failed send is not repeated forever.
/// </summary>
public sealed class DormantAccountMaintenance(
    IServiceScopeFactory scopes,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<DormantAccountMaintenance> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private static readonly AppointmentStatus[] HoldingStatuses = [.. AppointmentStateMachine.ActiveStatuses];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Identity:InactivityMaintenanceEnabled", true))
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Inactivity maintenance run failed; it will retry at the next tick");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One pass over the long-inactive accounts. Returns the number of warnings and deactivations it made.</summary>
    public async Task<(int Warned, int Deactivated)> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
        var email = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        var now = time.GetUtcNow();
        var cutoff = now - InactivityPolicy.WarnAfter;

        var candidates = await db.Users
            .Where(u => u.Status == UserStatus.Active && u.DeletedAt == null && (u.LastActivityAt ?? u.CreatedAt) < cutoff)
            .ToListAsync(ct);

        var notices = new List<(User User, InactivityAction Action)>();
        foreach (var user in candidates)
        {
            var action = InactivityPolicy.Decide(user, now, await HasUpcomingAppointmentAsync(db, user.Id, now, ct));
            switch (action)
            {
                case InactivityAction.Warn:
                    user.MarkInactivityWarned(now);
                    notices.Add((user, action));
                    break;
                case InactivityAction.Deactivate:
                    user.MarkDormant();
                    await RevokeSessionsAsync(db, user.Id, now, ct);
                    notices.Add((user, action));
                    break;
            }
        }

        await db.SaveChangesAsync(ct);
        foreach (var (user, action) in notices)
        {
            await SendNoticeAsync(email, user, action, ct);
        }

        return (notices.Count(n => n.Action == InactivityAction.Warn), notices.Count(n => n.Action == InactivityAction.Deactivate));
    }

    private static Task<bool> HasUpcomingAppointmentAsync(KekeBeautyDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        db.Appointments.AnyAsync(a => a.ClientUserId == userId && a.StartsAt > now && HoldingStatuses.Contains(a.Status), ct);

    private static async Task RevokeSessionsAsync(KekeBeautyDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var active = await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync(ct);
        foreach (var token in active)
        {
            token.Revoke(now);
        }
    }

    private async Task SendNoticeAsync(IEmailSender email, User user, InactivityAction action, CancellationToken ct)
    {
        var message = action == InactivityAction.Warn
            ? new EmailMessage(
                user.Email,
                "Votre compte Keke Beauty va être désactivé — Keke Beauty",
                $"Bonjour {user.FirstName},\n\nVous ne vous êtes pas connecté à Keke Beauty depuis {InactivityPolicy.WarnAfter.TotalDays:0} jours. " +
                $"Sans connexion d'ici {(InactivityPolicy.DeactivateAfter - InactivityPolicy.WarnAfter).TotalDays:0} jours, votre compte sera désactivé.\n\n" +
                "Pour le conserver, connectez-vous simplement. Rien n'est supprimé : vous pourrez réactiver votre compte à tout moment avec votre mot de passe.")
            : new EmailMessage(
                user.Email,
                "Votre compte Keke Beauty a été désactivé — Keke Beauty",
                $"Bonjour {user.FirstName},\n\nVotre compte a été désactivé après {InactivityPolicy.DeactivateAfter.TotalDays:0} jours sans connexion. " +
                "Pour le réactiver, connectez-vous avec votre adresse e-mail et votre mot de passe.");

        try
        {
            await email.SendAsync(message, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Inactivity notice ({Action}) could not be sent for user {UserId}", action, user.Id);
        }
    }
}
