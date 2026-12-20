using KekeBeauty.SharedKernel;

namespace KekeBeauty.Modules.Scheduling.Domain;

/// <summary>
/// An owner's invitation to a person to become the collaborator of a resource. Nothing is linked until the invitee accepts.
/// Only the SHA-256 hash of the single-use link token is stored.
/// </summary>
public sealed class TeamInvitation : Entity
{
    private TeamInvitation()
    {
    }

    public Guid EstablishmentId { get; private set; }
    public Guid ResourceId { get; private set; }
    public string Email { get; private set; } = string.Empty;
    public string TokenHash { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    public static TeamInvitation Create(Guid establishmentId, Guid resourceId, string email, string tokenHash, DateTimeOffset now, TimeSpan validity) => new()
    {
        EstablishmentId = establishmentId,
        ResourceId = resourceId,
        Email = email,
        TokenHash = tokenHash,
        CreatedAt = now,
        ExpiresAt = now + validity,
    };

    public bool IsPending(DateTimeOffset now) => AcceptedAt is null && CancelledAt is null && ExpiresAt > now;

    public void Cancel(DateTimeOffset now) => CancelledAt ??= now;
}
