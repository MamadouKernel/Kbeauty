using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Modules.Identity.Application;
using Microsoft.Extensions.Logging;

namespace KekeBeauty.Infrastructure.Billing;

/// <summary>
/// Tells operations that an automatic money movement has run out of retries. Always logged; e-mailed to the <c>payouts.operations_email</c> setting when that is set.
/// Never throws: an alert that cannot be sent must not break the payout that raised it.
/// </summary>
public sealed class PayoutAlerts(IEmailSender email, PayoutSettingsService payoutSettings, ILogger<PayoutAlerts> logger)
{
    public async Task RaiseAsync(string subject, string body, CancellationToken ct)
    {
        logger.LogError("{Subject}: {Body}", subject, body);
        try
        {
            var to = (await payoutSettings.GetAsync(ct)).OperationsEmail;
            if (to.Length == 0)
            {
                logger.LogWarning("payouts.operations_email is not set: the alert above was only logged");
                return;
            }

            await email.SendAsync(new EmailMessage(to, $"{subject} — Keke Beauty", body), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The operations alert could not be e-mailed");
        }
    }
}
