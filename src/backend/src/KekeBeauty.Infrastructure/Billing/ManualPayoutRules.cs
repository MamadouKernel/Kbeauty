using System.Globalization;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.SharedKernel;

namespace KekeBeauty.Infrastructure.Billing;

/// <summary>A rule that keeps money from moving on a manual run, as the daily run applies it.</summary>
public enum HoldReason
{
    /// <summary>The appointment ended less than the retention window ago.</summary>
    RetentionWindow,

    /// <summary>The amount to transfer is below the minimum.</summary>
    BelowMinimum,

    /// <summary>A dispute is open on the appointment. Never paid, not even with the SuperAdmin override.</summary>
    OpenDispute,
}

/// <summary>The body of a manual run. <c>Force</c> is the SuperAdmin override; <c>Reason</c> is mandatory with it.</summary>
public sealed record ManualRunInput(bool Force, string? Reason);

/// <summary>What a manual run leaves unpaid for one establishment, and why.</summary>
public sealed record HeldPayoutDto(Guid EstablishmentId, string EstablishmentName, decimal Amount, string Rule, string Reason);

/// <summary>What a manual run paid and held. <c>Notice</c> is set when the run did nothing on purpose (payouts disabled).</summary>
public sealed record ManualPayoutRunReport(IReadOnlyList<PayoutDto> Paid, IReadOnlyList<HeldPayoutDto> Held, decimal Total, string? Notice = null);

/// <summary>What a run would pay for one establishment, and which held rules it would override.</summary>
public sealed record ManualPayoutPreviewLine(Guid EstablishmentId, string EstablishmentName, decimal Amount, IReadOnlyList<string> Overridden);

public sealed record ManualPayoutPreview(IReadOnlyList<ManualPayoutPreviewLine> Lines, IReadOnlyList<HeldPayoutDto> Held, decimal Total);

/// <summary>Pure rules of the manual runs: who may force, which rules a force overrides, how a held item is labelled.</summary>
public static class ManualPayoutRules
{
    public static readonly Error ForceForbidden = new("admin.forbidden", "Seul le super administrateur peut forcer un reversement.");

    public const string DisabledNotice = "Les reversements sont désactivés (payouts.enabled = false) : aucun virement n'a été effectué.";

    /// <summary>Only a SuperAdmin may force, and a forced run must carry a reason (kept in the audit trail).</summary>
    public static Error? ValidateForce(AdminContext admin, ManualRunInput input)
    {
        if (!input.Force)
        {
            return null;
        }

        if (!admin.IsSuperAdmin || admin.IsSystem)
        {
            return ForceForbidden;
        }

        return AdminErrors.CleanReason(input.Reason) is null ? AdminErrors.ReasonRequired : null;
    }

    /// <summary>The retention window and the minimum can be forced. An open dispute can never be.</summary>
    public static bool IsOverridable(HoldReason reason) => reason != HoldReason.OpenDispute;

    public static string Code(HoldReason reason) => reason switch
    {
        HoldReason.RetentionWindow => "retention_window",
        HoldReason.BelowMinimum => "below_minimum",
        _ => "open_dispute",
    };

    public static string Describe(HoldReason reason, int retentionHours, decimal minimum) => reason switch
    {
        HoldReason.RetentionWindow => $"Rendez-vous terminé il y a moins de {retentionHours} h : versement après le délai de sécurité.",
        HoldReason.BelowMinimum => $"Montant inférieur au minimum de {minimum.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ')} XOF : reporté à la prochaine exécution.",
        _ => "Litige ouvert sur le rendez-vous : jamais versé tant qu'il n'est pas clos.",
    };
}
