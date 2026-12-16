namespace KekeBeauty.Modules.Identity.Application;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; init; } = "keke-beauty";
    public string Audience { get; init; } = "keke-beauty-web";

    /// <summary>HMAC key, at least 32 characters. Never committed: provided by environment/secret manager.</summary>
    public string SigningKey { get; init; } = string.Empty;

    public int AccessTokenMinutes { get; init; } = 15;
}

public sealed class GoogleAuthOptions
{
    /// <summary>Disabled until a Google OAuth client ID is configured.</summary>
    public bool Enabled { get; init; }

    public string ClientId { get; init; } = string.Empty;
}

public sealed class WhatsAppAuthOptions
{
    /// <summary>WhatsApp sign-in (a one-time code sent to a linked number, then the usual authenticator code). Off until switched on.</summary>
    public bool Enabled { get; init; }

    /// <summary>Approved WhatsApp authentication template: one body parameter (the code) and a copy-code button.</summary>
    public string OtpTemplate { get; init; } = "keke_otp";

    public string Language { get; init; } = "fr";
    public int CodeMinutes { get; init; } = 10;

    /// <summary>At most this many codes per number in ten minutes: a ceiling on WhatsApp costs and on harassment of a victim's phone.</summary>
    public int MaxCodesPer10Minutes { get; init; } = 3;
}

public sealed class AuthOptions
{
    public const string SectionName = "Auth";
    public const string RefreshCookieName = "kb_rt";
    public const string TrustedDeviceCookieName = "kb_td";

    public int RefreshTokenDays { get; init; } = 30;
    public int TrustedDeviceDays { get; init; } = 30;

    /// <summary>
    /// How long a refresh token just replaced is still accepted: the answer carrying the new one may be lost on a mobile network, and two tabs
    /// may refresh at the same moment. Later than that, a replaced token coming back is treated as stolen.
    /// </summary>
    public int RefreshReuseGraceSeconds { get; init; } = 60;
    public int MaxFailedLogins { get; init; } = 5;
    public int LockoutMinutes { get; init; } = 15;

    /// <summary>
    /// PBKDF2-HMAC-SHA512 iterations of new password hashes. 210 000 is the OWASP minimum; each sign-in attempt (even a failed one: a dummy hash
    /// equalises the timing) costs that much CPU, so measure the latency on the target hardware (aim for about 100 ms) before raising it.
    /// </summary>
    public int PasswordHashIterations { get; init; } = 210_000;

    /// <summary>Longest lock of the second factor after repeated failures (it starts at <see cref="LockoutMinutes"/> and doubles each time).</summary>
    public int TotpMaxLockoutHours { get; init; } = 24;
    public int ChallengeMinutes { get; init; } = 10;
    public int ResetPasswordMinutes { get; init; } = 60;
    public string WebBaseUrl { get; init; } = "http://localhost:4200";
    public string TotpIssuer { get; init; } = "Keke Beauty";
    public int AuthPermitPerMinute { get; init; } = 30;

    public GoogleAuthOptions Google { get; init; } = new();
    public WhatsAppAuthOptions WhatsApp { get; init; } = new();
}
