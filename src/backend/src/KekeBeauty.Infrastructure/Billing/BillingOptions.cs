namespace KekeBeauty.Infrastructure.Billing;

public sealed class CinetPayOptions
{
    public string ApiKey { get; init; } = string.Empty;
    public string SiteId { get; init; } = string.Empty;

    /// <summary>Secret used to verify the HMAC token of notifications. Never logged, never sent to the browser.</summary>
    public string SecretKey { get; init; } = string.Empty;

    public string BaseUrl { get; init; } = "https://api-checkout.cinetpay.com/v2";
}

/// <summary>WiniPayer checkout (docs.winipayer.com, API 2.0): the merchant's application key and token come from its Manager.</summary>
public sealed class WinipayOptions
{
    /// <summary>Header <c>X-Merchant-Apply</c>.</summary>
    public string ApplyKey { get; init; } = string.Empty;

    /// <summary>Header <c>X-Merchant-Token</c>. Secret: also keys the signature of our own callback URLs.</summary>
    public string Token { get; init; } = string.Empty;

    /// <summary><c>test</c> or <c>prod</c>: a TEST merchant account only works with <c>test</c>, a PROD one with <c>prod</c>.</summary>
    public string Env { get; init; } = "test";

    public string BaseUrl { get; init; } = "https://api-v2.winipayer.com";
}

public sealed class PaymentsOptions
{
    public const string SectionName = "Payments";
    public const string FakeProvider = "fake";
    public const string CinetPayProvider = "cinetpay";
    public const string WinipayProvider = "winipay";

    /// <summary><c>Fake</c> (development and tests only), <c>Winipay</c> or <c>CinetPay</c>.</summary>
    public string Provider { get; init; } = "Fake";

    /// <summary>Public address of the web application: where the customer is sent back after paying.</summary>
    public string WebBaseUrl { get; init; } = "http://localhost:4200";

    /// <summary>Public address of the API: where the provider posts its notifications.</summary>
    public string ApiBaseUrl { get; init; } = "http://localhost:8080";

    /// <summary>Shared secret of the simulated gateway: random for each process, never a fixed published value.</summary>
    public string FakeSecret { get; init; } = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    public CinetPayOptions CinetPay { get; init; } = new();
    public WinipayOptions Winipay { get; init; } = new();

    public bool IsFake => string.Equals(Provider, "Fake", StringComparison.OrdinalIgnoreCase);
}

public sealed class BillingOptions
{
    public const string SectionName = "Billing";

    /// <summary>Days after the due date before an unpaid subscription loses its premium features (PRD BIL-05).</summary>
    public int GraceDays { get; init; } = 7;
}

/// <summary>
/// Automatic payouts: the daily run and the retries of failed transfers. These values are the fallback used when the back-office has not set
/// the matching <c>payouts.*</c> key (see <c>PayoutSettingsService</c>); no production value is set here.
/// <c>Payouts:MaintenanceEnabled=false</c> switches the daily job off for this instance (second instance, tests), whatever the back-office says.
/// </summary>
public sealed class PayoutOptions
{
    public const string SectionName = "Payouts";

    /// <summary>Hour of the daily run, Africa/Abidjan time (0 to 23).</summary>
    public int RunHour { get; init; } = 9;

    /// <summary>Smallest amount (XOF) transferred to one establishment or collaborator in one run; less carries over to the next run.</summary>
    public decimal MinimumAmount { get; init; } = 5000;

    /// <summary>Hours after the end of an appointment before its payment can be paid out. Covers the 7-day dispute window (AD-E1).</summary>
    public int RetentionHours { get; init; } = 168;

    /// <summary>Where the alert goes when the automatic retries run out. Empty: the alert is only logged.</summary>
    public string OperationsEmail { get; init; } = string.Empty;

    /// <summary>Whether the daily run pays out at all (<c>payouts.enabled</c> in the back-office).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>A manual payout or a global run of at least this amount (XOF) needs a second admin's approval (<c>payouts.approval_threshold</c>).</summary>
    public decimal ApprovalThreshold { get; init; } = 500000;

    /// <summary>
    /// A collaborator's amount (XOF) of at least this value is held by the daily run until a second admin approves it (<c>payouts.collaborator_approval_threshold</c>).
    /// Separate from <see cref="ApprovalThreshold"/>: 0 means every collaborator payout needs approval.
    /// </summary>
    public decimal CollaboratorApprovalThreshold { get; init; } = 500000;
}
