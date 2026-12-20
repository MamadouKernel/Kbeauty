using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Infrastructure.Scheduling;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KekeBeauty.Infrastructure.Billing;

public sealed record DailyPayoutReport(PayoutRunReport Establishments, PayoutRunReport Collaborators);

/// <summary>
/// The daily money run (09:00 Africa/Abidjan by default, <c>Payouts:RunHour</c>): pays the establishments and the collaborators with what is due,
/// by the same rules as the back-office runs but with the system as actor. Ticks every ten minutes and runs once per day.
/// The hour and the on/off switch are read from the back-office at each tick.
/// </summary>
public sealed class PayoutRunMaintenance(
    IServiceScopeFactory scopes,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<PayoutRunMaintenance> logger) : MaintenanceWorker(time, configuration, logger, PayoutOptions.SectionName, TimeSpan.FromMinutes(10))
{
    private static readonly TimeZoneInfo Zone = AppointmentWorkflow.ZoneOf(PayoutRules.TimeZoneId);

    private readonly TimeProvider clock = time;
    private readonly ILogger<PayoutRunMaintenance> log = logger;

    // ponytail: the day of the last run is kept in memory; after a restart past the run hour the run happens once more, which is harmless (idempotent). Persist in AppSettings if that matters.
    private DateOnly? lastRunDay;

    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var settings = await CurrentSettingsAsync(cancellationToken);
        if (!settings.Enabled || !PayoutRules.ShouldRunDaily(now, settings.RunHour, lastRunDay, Zone))
        {
            return;
        }

        var report = await RunOnceAsync(cancellationToken);
        lastRunDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);
        log.LogInformation(
            "Daily payout run: {Payouts} establishment payout(s) for {Total} XOF, {Skipped} skipped; {CollaboratorPayouts} collaborator payout(s) for {CollaboratorTotal} XOF, {CollaboratorSkipped} skipped",
            report.Establishments.Payouts, report.Establishments.Total, report.Establishments.Skipped,
            report.Collaborators.Payouts, report.Collaborators.Total, report.Collaborators.Skipped);
    }

    private async Task<PayoutSettingsDto> CurrentSettingsAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PayoutSettingsService>().GetAsync(ct);
    }

    /// <summary>Runs the due payouts once, whatever the time of day. Used by the daily tick and by tests.</summary>
    public async Task<DailyPayoutReport> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (!(await scope.ServiceProvider.GetRequiredService<PayoutSettingsService>().GetAsync(ct)).Enabled)
        {
            return new DailyPayoutReport(new PayoutRunReport(0, 0, 0), new PayoutRunReport(0, 0, 0));
        }

        // Held balances (at or above the threshold) are opened for a second admin first; the run itself never pays them (AD-E3).
        await scope.ServiceProvider.GetRequiredService<PayoutApprovalService>().RequestHeldAsync(ct);
        var establishments = await scope.ServiceProvider.GetRequiredService<PayoutService>().RunDueAsync(ct);
        var collaborators = await scope.ServiceProvider.GetRequiredService<CollaboratorPayoutService>().RunDueAsync(ct);
        return new DailyPayoutReport(establishments, collaborators);
    }
}
