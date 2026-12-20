using System.Globalization;
using KekeBeauty.Infrastructure.Billing;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Modules.Identity.Application;
using KekeBeauty.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KekeBeauty.Infrastructure.Admin;

/// <summary>The automatic payout parameters, as the SuperAdmin sees and sets them.</summary>
public sealed record PayoutSettingsDto(int RunHour, decimal MinimumAmount, int RetentionHours, string OperationsEmail, bool Enabled, decimal ApprovalThreshold, decimal CollaboratorApprovalThreshold);

/// <summary>
/// A change of the payout parameters. The reason is mandatory and kept in the audit trail. An absent <see cref="ApprovalThreshold"/> keeps the stored one
/// (a body that omits it must not silently set 0, which would make every payout need approval).
/// </summary>
public sealed record PayoutSettingsUpdate(int RunHour, decimal MinimumAmount, int RetentionHours, string? OperationsEmail, bool Enabled, string? Reason, decimal? ApprovalThreshold = null, decimal? CollaboratorApprovalThreshold = null);

/// <summary>
/// Pure rules of the payout parameters: bounds, and how the stored rows fall back to <see cref="PayoutOptions"/> when a key is not set.
/// </summary>
public static class PayoutSettingRules
{
    public const int MinRunHour = 0;
    public const int MaxRunHour = 23;
    public const decimal MinMinimumAmount = 0;
    public const decimal MaxMinimumAmount = 100000;
    // The 7-day dispute window (DisputeService.ClaimWindow): a payout never leaves before a dispute can still be filed (AD-E1).
    public const int MinRetentionHours = 168;
    public const int MaxRetentionHours = 720;
    // 0 means every payout needs approval; 100 M XOF is above any single establishment's balance.
    public const decimal MinApprovalThreshold = 0;
    public const decimal MaxApprovalThreshold = 100000000;

    public static Error? Validate(PayoutSettingsUpdate input)
    {
        if (input.RunHour is < MinRunHour or > MaxRunHour)
        {
            return AdminErrors.Invalid($"L'heure du versement quotidien doit être comprise entre {MinRunHour} et {MaxRunHour}.");
        }

        if (input.MinimumAmount is < MinMinimumAmount or > MaxMinimumAmount)
        {
            return AdminErrors.Invalid($"Le montant minimum doit être compris entre {MinMinimumAmount:N0} et {MaxMinimumAmount:N0} XOF.");
        }

        if (input.RetentionHours is < MinRetentionHours or > MaxRetentionHours)
        {
            return AdminErrors.Invalid($"Le délai après la fin du rendez-vous doit être compris entre {MinRetentionHours} et {MaxRetentionHours} heures.");
        }

        if (!IsThresholdInRange(input.ApprovalThreshold))
        {
            return AdminErrors.Invalid($"Le seuil d'approbation doit être compris entre {MinApprovalThreshold:N0} et {MaxApprovalThreshold:N0} XOF.");
        }

        if (!IsThresholdInRange(input.CollaboratorApprovalThreshold))
        {
            return AdminErrors.Invalid($"Le seuil d'approbation des collaboratrices doit être compris entre {MinApprovalThreshold:N0} et {MaxApprovalThreshold:N0} XOF.");
        }

        if (!IsEmptyOrValidEmail(input.OperationsEmail))
        {
            return AdminErrors.Invalid("L'adresse e-mail des opérations n'est pas valide (laissez le champ vide pour ne pas en envoyer).");
        }

        return AdminErrors.CleanReason(input.Reason) is null ? AdminErrors.ReasonRequired : null;
    }

    /// <summary>Builds the values as they are stored. The e-mail is trimmed; an empty one is stored as is (no alert e-mail).</summary>
    public static IReadOnlyDictionary<string, string> ToValues(PayoutSettingsDto settings) => new Dictionary<string, string>
    {
        [PayoutSettingsService.RunHourKey] = settings.RunHour.ToString(CultureInfo.InvariantCulture),
        [PayoutSettingsService.MinimumAmountKey] = settings.MinimumAmount.ToString(CultureInfo.InvariantCulture),
        [PayoutSettingsService.RetentionHoursKey] = settings.RetentionHours.ToString(CultureInfo.InvariantCulture),
        [PayoutSettingsService.OperationsEmailKey] = settings.OperationsEmail,
        [PayoutSettingsService.EnabledKey] = settings.Enabled.ToString(),
        [PayoutSettingsService.ApprovalThresholdKey] = settings.ApprovalThreshold.ToString(CultureInfo.InvariantCulture),
        [PayoutSettingsService.CollaboratorApprovalThresholdKey] = settings.CollaboratorApprovalThreshold.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// The effective values: a stored row wins when it is valid; a missing or invalid row falls back to the configuration section.
    /// </summary>
    public static PayoutSettingsDto Resolve(IReadOnlyDictionary<string, string> rows, PayoutOptions defaults) => new(
        AppSettingsService.Number(rows, PayoutSettingsService.RunHourKey, defaults.RunHour, MinRunHour, MaxRunHour),
        Decimal(rows, PayoutSettingsService.MinimumAmountKey, defaults.MinimumAmount, MinMinimumAmount, MaxMinimumAmount),
        AppSettingsService.Number(rows, PayoutSettingsService.RetentionHoursKey, defaults.RetentionHours, MinRetentionHours, MaxRetentionHours),
        Email(rows, PayoutSettingsService.OperationsEmailKey, defaults.OperationsEmail),
        rows.TryGetValue(PayoutSettingsService.EnabledKey, out var enabled) ? enabled == bool.TrueString : defaults.Enabled,
        Decimal(rows, PayoutSettingsService.ApprovalThresholdKey, defaults.ApprovalThreshold, MinApprovalThreshold, MaxApprovalThreshold),
        Decimal(rows, PayoutSettingsService.CollaboratorApprovalThresholdKey, defaults.CollaboratorApprovalThreshold, MinApprovalThreshold, MaxApprovalThreshold));

    /// <summary>An absent threshold is not checked: the stored one is kept.</summary>
    private static bool IsThresholdInRange(decimal? value) => value is null or >= MinApprovalThreshold and <= MaxApprovalThreshold;

    private static decimal Decimal(IReadOnlyDictionary<string, string> rows, string key, decimal fallback, decimal min, decimal max) =>
        rows.TryGetValue(key, out var stored)
        && decimal.TryParse(stored, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
        && value >= min && value <= max
            ? value
            : fallback;

    private static string Email(IReadOnlyDictionary<string, string> rows, string key, string fallback) =>
        rows.TryGetValue(key, out var stored) && IsEmptyOrValidEmail(stored) ? stored : fallback;

    private static bool IsEmptyOrValidEmail(string? email)
    {
        var trimmed = email?.Trim() ?? string.Empty;
        return trimmed.Length == 0 || PasswordRules.IsValidEmail(trimmed);
    }
}

/// <summary>
/// The payout parameters, stored in <c>admin.app_settings</c> under <c>payouts.*</c> keys. The daily run and the rules read them at each run.
/// </summary>
public sealed class PayoutSettingsService(KekeBeautyDbContext db, IOptions<PayoutOptions> options, TimeProvider time)
{
    public const string RunHourKey = "payouts.run_hour";
    public const string MinimumAmountKey = "payouts.minimum_amount";
    public const string RetentionHoursKey = "payouts.retention_hours";
    public const string OperationsEmailKey = "payouts.operations_email";
    public const string EnabledKey = "payouts.enabled";
    public const string ApprovalThresholdKey = "payouts.approval_threshold";
    public const string CollaboratorApprovalThresholdKey = "payouts.collaborator_approval_threshold";

    private static readonly string[] AllKeys = [RunHourKey, MinimumAmountKey, RetentionHoursKey, OperationsEmailKey, EnabledKey, ApprovalThresholdKey, CollaboratorApprovalThresholdKey];

    public async Task<PayoutSettingsDto> GetAsync(CancellationToken ct)
    {
        var rows = await db.AppSettings.AsNoTracking().Where(s => AllKeys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        return PayoutSettingRules.Resolve(rows, options.Value);
    }

    public async Task<Result<PayoutSettingsDto>> UpdateAsync(AdminContext admin, PayoutSettingsUpdate input, CancellationToken ct)
    {
        var problem = PayoutSettingRules.Validate(input);
        if (problem is not null)
        {
            return Result.Failure<PayoutSettingsDto>(problem);
        }

        var before = await GetAsync(ct);
        var after = new PayoutSettingsDto(input.RunHour, input.MinimumAmount, input.RetentionHours, input.OperationsEmail?.Trim() ?? string.Empty, input.Enabled, input.ApprovalThreshold ?? before.ApprovalThreshold, input.CollaboratorApprovalThreshold ?? before.CollaboratorApprovalThreshold);

        // Every save pins all five values in the table, so the configuration is only a fallback from then on.
        await AppSettingsService.StageAsync(db, PayoutSettingRules.ToValues(after), admin, time.GetUtcNow(), ct);
        if (after != before)
        {
            Audit.Add(db, admin, time, "settings.payouts.update", "Settings", Guid.Empty, new { reason = AdminErrors.CleanReason(input.Reason), old = before, @new = after });
        }

        await db.SaveChangesAsync(ct);
        return Result.Success(after);
    }
}
