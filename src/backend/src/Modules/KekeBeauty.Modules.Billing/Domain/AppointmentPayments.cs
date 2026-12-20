using KekeBeauty.SharedKernel;

namespace KekeBeauty.Modules.Billing.Domain;

public enum AppointmentPaymentKind
{
    /// <summary>A percentage of the price, paid to book.</summary>
    Deposit,

    /// <summary>The whole price, paid to book.</summary>
    Full,
}

public enum AppointmentPaymentStatus
{
    /// <summary>The client was sent to the payment page and has not paid yet.</summary>
    Awaiting,

    Paid,

    /// <summary>The provider refused the payment.</summary>
    Failed,

    /// <summary>The client never paid within the hold: the slot was released.</summary>
    Expired,

    /// <summary>A refund is due and its transfer has been started.</summary>
    RefundPending,

    Refunded,

    /// <summary>The refund transfer failed; an admin retries it from the back-office.</summary>
    RefundFailed,
}

/// <summary>
/// What a client pays online to book an appointment (deposit or full price): the money collected by the platform for an establishment.
/// The platform fee is frozen at payment time; <see cref="NetAmount"/> is what the establishment will be paid out.
/// </summary>
public sealed class AppointmentPayment : Entity
{
    public required Guid AppointmentId { get; init; }
    public required Guid EstablishmentId { get; init; }
    public required Guid ClientUserId { get; init; }
    public required AppointmentPaymentKind Kind { get; init; }

    /// <summary>What the client pays.</summary>
    public required decimal Amount { get; init; }

    public string CurrencyCode { get; init; } = "XOF";
    public decimal PlatformFee { get; init; }
    public decimal NetAmount { get; init; }
    public AppointmentPaymentStatus Status { get; set; } = AppointmentPaymentStatus.Awaiting;

    /// <summary>The gateway transaction (<see cref="Payment"/>) the client pays through.</summary>
    public Guid? PaymentId { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PaidAt { get; set; }

    /// <summary>The hosted payment page of the current gateway transaction, so a client who left can come back to it.</summary>
    public string? PaymentUrl { get; set; }

    /// <summary>Set once the establishment's share has been included in a payout.</summary>
    public Guid? PayoutId { get; set; }

    public string? RefundTransactionId { get; set; }
    public string? RefundProviderReference { get; set; }
    public DateTimeOffset? RefundedAt { get; set; }
    public string? RefundError { get; set; }

    /// <summary>Refund transfers that failed so far. Operations are alerted when the automatic retries run out.</summary>
    public int RefundAttempts { get; set; }

    /// <summary>When the next automatic attempt is due; null when none is scheduled (card refund, or retries exhausted).</summary>
    public DateTimeOffset? RefundRetryAt { get; set; }

    /// <summary>
    /// What goes back to the client when only a part is refunded (late-cancellation fee kept). Null means the whole <see cref="Amount"/>.
    /// </summary>
    public decimal? RefundAmount { get; set; }

    /// <summary>What the establishment earns from a payment that was only partly refunded (the retained part, net of the platform fee).</summary>
    public decimal? RetainedNet { get; set; }
}

public enum PayoutStatus
{
    Pending,
    Succeeded,
    Failed,
}

/// <summary>A transfer of the money owed to an establishment (the sum of the net amounts of its completed, paid appointments).</summary>
public sealed class Payout : Entity
{
    public required Guid EstablishmentId { get; init; }
    public required decimal Amount { get; set; }
    public string CurrencyCode { get; init; } = "XOF";
    public required string Operator { get; init; }
    public required string Account { get; init; }
    public required string AccountName { get; init; }
    public required string Provider { get; init; }
    public required string TransactionId { get; init; }
    public string? ProviderReference { get; set; }
    public PayoutStatus Status { get; set; } = PayoutStatus.Pending;
    public string? Error { get; set; }
    public Guid? CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>The credits paid with this transfer (corrections for refused advances), already included in <see cref="Amount"/>.</summary>
    public decimal CreditAmount { get; set; }
}

public enum PayoutApprovalKind
{
    /// <summary>One establishment's payout.</summary>
    Manual,

    /// <summary>The back-office run over every establishment.</summary>
    GlobalRun,

    /// <summary>One collaborator's amount in one establishment, held by the daily run (<c>payouts.collaborator_approval_threshold</c>).</summary>
    CollaboratorRun,
}

public enum PayoutApprovalStatus
{
    Pending,
    Approved,
    Rejected,
}

/// <summary>
/// A payout at or above the approval threshold, waiting for a second admin. Nothing moves while it is pending; approving it runs the payout
/// (once), rejecting it ends it with a reason. <see cref="EstablishmentId"/> is null for a global run.
/// <see cref="CollaboratorUserId"/> is set only for a <see cref="PayoutApprovalKind.CollaboratorRun"/> (the collaborator paid, in <see cref="EstablishmentId"/>).
/// </summary>
public sealed class PayoutApprovalRequest : Entity
{
    public Guid? EstablishmentId { get; init; }

    /// <summary>The collaborator whose amount is held, for a <see cref="PayoutApprovalKind.CollaboratorRun"/> request.</summary>
    public Guid? CollaboratorUserId { get; init; }
    public required decimal Amount { get; init; }
    public required PayoutApprovalKind Kind { get; init; }
    public required Guid RequestedBy { get; init; }
    public DateTimeOffset RequestedAt { get; init; } = DateTimeOffset.UtcNow;
    public PayoutApprovalStatus Status { get; set; } = PayoutApprovalStatus.Pending;
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>Why the request was rejected.</summary>
    public string? Reason { get; set; }

    /// <summary>A global run requested with the SuperAdmin override: approving it runs the same override, with this reason.</summary>
    public bool Forced { get; init; }
    public string? ForceReason { get; init; }
}

public enum TipPaymentStatus
{
    /// <summary>The client was sent to the payment page and has not paid yet.</summary>
    Awaiting,

    Paid,

    /// <summary>The provider refused the payment.</summary>
    Failed,
}

/// <summary>A tip a client pays online for the collaborator who served her. The platform holds it until it is paid out to the collaborator.</summary>
public sealed class TipPayment : Entity
{
    public required Guid AppointmentId { get; init; }
    public required Guid EstablishmentId { get; init; }
    public required Guid ClientUserId { get; init; }
    public required Guid CollaboratorUserId { get; init; }
    public required decimal Amount { get; init; }
    public string CurrencyCode { get; init; } = "XOF";
    public TipPaymentStatus Status { get; set; } = TipPaymentStatus.Awaiting;

    /// <summary>The gateway transaction (<see cref="Payment"/>) the client pays through.</summary>
    public Guid? PaymentId { get; set; }

    public string? PaymentUrl { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PaidAt { get; set; }

    /// <summary>Set once the tip has been included in a payout to the collaborator.</summary>
    public Guid? CollaboratorPayoutId { get; set; }
}

/// <summary>Where a collaborator is paid: her own mobile-money account, chosen by her.</summary>
public sealed class CollaboratorPayoutAccount : Entity
{
    public required Guid UserId { get; init; }
    public required string Operator { get; set; }
    public required string Account { get; set; }
    public required string AccountName { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A transfer to a collaborator: the commissions of her finished services plus the tips paid online for her.
/// Commissions are advanced by the platform against the establishment's balance (netted from its next payout); tips are the platform's to pay.
/// </summary>
public sealed class CollaboratorPayout : Entity
{
    public required Guid UserId { get; init; }
    public required Guid EstablishmentId { get; init; }
    public required decimal CommissionAmount { get; set; }
    public required decimal TipAmount { get; set; }
    public required decimal Amount { get; set; }
    public string CurrencyCode { get; init; } = "XOF";
    public required string Operator { get; init; }
    public required string Account { get; init; }
    public required string AccountName { get; init; }
    public required string Provider { get; init; }
    public required string TransactionId { get; init; }
    public string? ProviderReference { get; set; }
    public PayoutStatus Status { get; set; } = PayoutStatus.Pending;
    public string? Error { get; set; }
    public Guid? CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>The establishment payout this advance was deducted from; null while the advance is still outstanding.</summary>
    public Guid? SettledAgainstPayoutId { get; set; }
}

/// <summary>
/// A correction owed to an establishment: a collaborator advance was netted from its payout, then refused by the operator. The credit equals
/// the released advance; the next establishment payout pays it and marks it consumed, once.
/// </summary>
public sealed class EstablishmentCredit : Entity
{
    public required Guid EstablishmentId { get; init; }
    public required decimal Amount { get; init; }
    public required string Reason { get; init; }

    /// <summary>The refused advance this credit corrects. Unique: one advance produces at most one credit.</summary>
    public required Guid CollaboratorPayoutId { get; init; }

    /// <summary>The establishment payout that netted the advance, and so debited the establishment for it.</summary>
    public required Guid DebitedPayoutId { get; init; }

    /// <summary>The payout that paid this credit; null while it is still owed.</summary>
    public Guid? ConsumedByPayoutId { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ConsumedAt { get; set; }
}
