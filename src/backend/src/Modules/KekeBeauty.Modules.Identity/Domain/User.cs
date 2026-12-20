using KekeBeauty.SharedKernel;

namespace KekeBeauty.Modules.Identity.Domain;

public static class AppRoles
{
    public const string Client = "Client";
    public const string PartnerOwner = "PartnerOwner";
    public const string PartnerStaff = "PartnerStaff";
    public const string Admin = "Admin";
    public const string SuperAdmin = "SuperAdmin";
    public const string AdminKyc = "AdminKyc";
    public const string AdminSupport = "AdminSupport";
    public const string AdminAccountant = "AdminAccountant";

    /// <summary>Roles a visitor may pick when creating an account (admins are created by a SuperAdmin).</summary>
    public static readonly IReadOnlyList<string> SelfServiceRoles = [Client, PartnerOwner];

    /// <summary>All back-office roles (SuperAdmin, generalist Admin, and specialized roles).</summary>
    public static readonly IReadOnlyList<string> AllAdminRoles = [SuperAdmin, Admin, AdminKyc, AdminSupport, AdminAccountant];

    /// <summary>Admin roles that a SuperAdmin can grant or revoke.</summary>
    public static readonly IReadOnlyList<string> DelegatedAdminRoles = [Admin, AdminKyc, AdminSupport, AdminAccountant];
}

public enum UserStatus
{
    Active,
    Suspended,

    /// <summary>Deactivated after a long inactivity. Reversible: the right password signs the person back in.</summary>
    Dormant,
}

public sealed class User : Entity
{
    private User()
    {
    }

    /// <summary>Lower-cased, trimmed e-mail (stored as citext, unique).</summary>
    public string Email { get; private set; } = string.Empty;

    /// <summary>The person proved they own the address (reset link or Google). Not needed to sign in; required to become an administrator.</summary>
    public bool EmailConfirmed { get; private set; }
    public string? PasswordHash { get; private set; }
    public string FirstName { get; private set; } = string.Empty;
    public string LastName { get; private set; } = string.Empty;
    public List<string> Roles { get; private set; } = [];
    public UserStatus Status { get; private set; } = UserStatus.Active;
    public int FailedLoginCount { get; private set; }
    public DateTimeOffset? LockedUntil { get; private set; }

    /// <summary>TOTP secret protected with ASP.NET Data Protection. Pending until <see cref="TotpEnabled"/>.</summary>
    public string? TotpSecretProtected { get; private set; }

    public bool TotpEnabled { get; private set; }

    /// <summary>Last accepted TOTP time step; codes at or before it are rejected (replay protection).</summary>
    public long? TotpLastStep { get; private set; }

    /// <summary>
    /// Wrong second-factor codes (authenticator or recovery) since the last success or lock. Counted per account, not per sign-in attempt:
    /// an attacker who knows the password gets a handful of guesses, however many sign-in attempts they open.
    /// </summary>
    public int TotpFailedCount { get; private set; }

    /// <summary>The second factor accepts no code until then (the password is not affected).</summary>
    public DateTimeOffset? TotpLockedUntil { get; private set; }

    /// <summary>How many times in a row the second factor has locked: each lock lasts twice as long as the previous one.</summary>
    public int TotpLockoutLevel { get; private set; }

    public string? GoogleSubject { get; private set; }

    /// <summary>E.164 number linked to the account by a WhatsApp code; used for WhatsApp sign-in and nothing else.</summary>
    public string? PhoneNumber { get; private set; }

    public DateTimeOffset? PhoneVerifiedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the person accepted the terms and the privacy policy (proof of consent, ARTCI).</summary>
    public DateTimeOffset? TermsAcceptedAt { get; private set; }

    /// <summary>Set when the account was erased on the owner's request; the row remains for referential integrity only.</summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>Last successful sign-in or session refresh, throttled (see <see cref="RecordActivity"/>). Null until the first one.</summary>
    public DateTimeOffset? LastActivityAt { get; private set; }

    /// <summary>When the "your account will be deactivated" notice was sent for the current period of inactivity.</summary>
    public DateTimeOffset? InactivityWarnedAt { get; private set; }

    public static User Register(string email, string firstName, string lastName, string role, bool emailConfirmed, DateTimeOffset now) => new()
    {
        Email = email,
        FirstName = firstName,
        LastName = lastName,
        Roles = [role],
        EmailConfirmed = emailConfirmed,
        CreatedAt = now,
    };

    public void AcceptTerms(DateTimeOffset now) => TermsAcceptedAt = now;

    public void LinkPhone(string e164, DateTimeOffset now)
    {
        PhoneNumber = e164;
        PhoneVerifiedAt = now;
    }

    public void UnlinkPhone()
    {
        PhoneNumber = null;
        PhoneVerifiedAt = null;
    }

    /// <summary>Right to erasure: nothing personal survives, the account can no longer sign in.</summary>
    public void Anonymize(DateTimeOffset now)
    {
        Email = $"deleted-{Id:N}@deleted.invalid";
        FirstName = "Compte";
        LastName = "supprimé";
        EmailConfirmed = false;
        PasswordHash = null;
        TotpSecretProtected = null;
        TotpEnabled = false;
        TotpLastStep = null;
        GoogleSubject = null;
        PhoneNumber = null;
        PhoneVerifiedAt = null;
        FailedLoginCount = 0;
        LockedUntil = null;
        ResetTotpFailures();
        Status = UserStatus.Suspended;
        DeletedAt = now;
    }

    public bool IsLocked(DateTimeOffset now) => LockedUntil is { } until && until > now;

    public bool IsTotpLocked(DateTimeOffset now) => TotpLockedUntil is { } until && until > now;

    /// <summary>
    /// Counts one wrong code. After <paramref name="maxAttempts"/> of them the second factor locks for <paramref name="baseLock"/>, then twice
    /// as long at each repeat, up to <paramref name="maxLock"/> (a successful code starts again from zero).
    /// </summary>
    public void RegisterFailedTotp(DateTimeOffset now, int maxAttempts, TimeSpan baseLock, TimeSpan maxLock)
    {
        TotpFailedCount++;
        if (TotpFailedCount < maxAttempts)
        {
            return;
        }

        var minutes = Math.Min(baseLock.TotalMinutes * Math.Pow(2, TotpLockoutLevel), maxLock.TotalMinutes);
        TotpLockedUntil = now + TimeSpan.FromMinutes(minutes);
        TotpLockoutLevel = Math.Min(TotpLockoutLevel + 1, 16);
        TotpFailedCount = 0;
    }

    public void ResetTotpFailures()
    {
        TotpFailedCount = 0;
        TotpLockedUntil = null;
        TotpLockoutLevel = 0;
    }

    public void SetPassword(string passwordHash)
    {
        PasswordHash = passwordHash;
        FailedLoginCount = 0;
        LockedUntil = null;
    }

    public void ConfirmEmail() => EmailConfirmed = true;

    public void RegisterFailedLogin(DateTimeOffset now, int maxAttempts, TimeSpan lockout)
    {
        FailedLoginCount++;
        if (FailedLoginCount >= maxAttempts)
        {
            LockedUntil = now + lockout;
            FailedLoginCount = 0;
        }
    }

    public void ResetFailedLogins()
    {
        FailedLoginCount = 0;
        LockedUntil = null;
    }

    public void UpdateProfile(string firstName, string lastName)
    {
        FirstName = firstName;
        LastName = lastName;
    }

    public void BeginTotp(string protectedSecret)
    {
        TotpSecretProtected = protectedSecret;
        TotpEnabled = false;
        TotpLastStep = null;
    }

    public void EnableTotp(long step)
    {
        TotpEnabled = true;
        TotpLastStep = step;
    }

    public void RecordTotpStep(long step) => TotpLastStep = step;

    /// <summary>Removes every way in that was set up before the owner of the address was known.</summary>
    public void DropUnprovenAccess()
    {
        PasswordHash = null;
        TotpSecretProtected = null;
        TotpEnabled = false;
        TotpLastStep = null;
        ResetTotpFailures();
        UnlinkPhone();
    }

    public void LinkGoogle(string subject) => GoogleSubject = subject;

    public void Suspend() => Status = UserStatus.Suspended;

    public void Reactivate() => Status = UserStatus.Active;

    /// <summary>
    /// Records a sign-in or a session refresh. Written at most once a day so that a busy session does not write on every refresh.
    /// A dormant account that signs in again is active once more, and its inactivity notice starts over.
    /// </summary>
    public void RecordActivity(DateTimeOffset now)
    {
        if (Status == UserStatus.Dormant)
        {
            Status = UserStatus.Active;
        }

        if (LastActivityAt is { } last && now - last < TimeSpan.FromDays(1))
        {
            return;
        }

        LastActivityAt = now;
        InactivityWarnedAt = null;
    }

    /// <summary>Deactivates an active account after inactivity. Reversible through <see cref="RecordActivity"/>.</summary>
    public void MarkDormant()
    {
        if (Status == UserStatus.Active)
        {
            Status = UserStatus.Dormant;
        }
    }

    public void MarkInactivityWarned(DateTimeOffset now) => InactivityWarnedAt = now;

    /// <summary>Replaces the whole list so that change tracking sees the new value.</summary>
    public void SetRoles(IEnumerable<string> roles) => Roles = roles.Distinct().ToList();
}
