using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Modules.Billing.Domain;
using KekeBeauty.SharedKernel;

namespace KekeBeauty.Infrastructure.Billing;

public static class PayoutApprovalErrors
{
    public static readonly Error NotFound = new("payout.approval.not_found", "Demande de reversement introuvable.");
    public static readonly Error SelfApproval = new("payout.approval.self_action", "Vous ne pouvez pas approuver une demande de reversement que vous avez faite vous-même.");
    public static readonly Error AlreadyPending = new("payout.approval.already_pending", "Une demande de reversement est déjà en attente pour cet élément.");

    public static Error AmountChanged(decimal approved, decimal current) => new(
        "payout.approval.amount_changed",
        $"Le montant à verser est passé de {approved:N0} à {current:N0} XOF depuis la demande : refusez-la, une nouvelle demande sera ouverte pour le montant actuel.");
}

/// <summary>Pure rules of the two-person approval: when a payout needs it, and who may decide.</summary>
public static class PayoutApprovalRules
{
    /// <summary>A payout of at least the threshold needs a second admin. An empty payout never does: there is nothing to approve.</summary>
    public static bool RequiresApproval(decimal amount, decimal threshold) => amount > 0 && amount >= threshold;

    /// <summary>The requester can never approve their own request, and only a pending one can be approved.</summary>
    public static Error? CanApprove(PayoutApprovalStatus status, Guid requestedBy, Guid approver) =>
        requestedBy == approver ? PayoutApprovalErrors.SelfApproval
        : status != PayoutApprovalStatus.Pending ? AdminErrors.InvalidTransition
        : null;
}
