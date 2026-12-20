using KekeBeauty.Infrastructure.Partner;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Modules.Identity.Application;
using KekeBeauty.Modules.Identity.Domain;
using KekeBeauty.Modules.Scheduling.Domain;
using KekeBeauty.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KekeBeauty.Infrastructure.Scheduling;

/// <summary>
/// Invitation flow of the team: the owner invites an e-mail address for a resource, and the invitee links the resource to her own
/// account by accepting the single-use link. Nothing is linked before that.
/// </summary>
public sealed class TeamInvitationService(KekeBeautyDbContext db, TimeProvider time, IEmailSender email, IOptions<AuthOptions> authOptions)
{
    /// <summary>An invitation link is valid for a week.</summary>
    public static readonly TimeSpan Validity = TimeSpan.FromDays(7);

    private static readonly Error InvitationNotFound = new("team.invitation.not_found", "Invitation introuvable.");
    private static readonly Error InvitationExpired = new("team.invitation.expired", "Cette invitation a expiré. Demandez à l'établissement de vous en envoyer une nouvelle.");
    private static readonly Error InvitationNotPending = new("team.invitation.not_pending", "Cette invitation a déjà été utilisée ou annulée.");
    private static readonly Error WrongAccount = new("team.invitation.wrong_account", "Cette invitation a été envoyée à une autre adresse e-mail. Connectez-vous avec le compte de cette adresse.");
    private static readonly Error InvitationNotSent = new("team.invitation.not_sent", "L'invitation n'a pas pu être envoyée par e-mail. Réessayez dans quelques minutes.");
    private static readonly Error AccountNotFound = new("team.account_not_found", "Compte introuvable.");
    private static readonly Error ResourceNotFound = new("team.not_found", "Collaboratrice introuvable.");
    public static readonly Error NotEligible = new("team.not_eligible", "Ce compte ne peut pas devenir collaboratrice (propriétaire, administrateur ou compte suspendu).");

    // ───────── Owner ─────────

    /// <summary>
    /// Invites <paramref name="address"/> for the resource and cancels the resource's previous pending invitation. Changes are only staged:
    /// the caller saves them with its own changes, so a failed e-mail leaves nothing behind.
    /// </summary>
    public async Task<Result> InviteAsync(Resource resource, string address, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var existing = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == address && u.DeletedAt == null, ct);
        if (existing is not null && !IsEligible(existing))
        {
            return Result.Failure(NotEligible);
        }

        var pending = await db.TeamInvitations.Where(i => i.ResourceId == resource.Id && i.AcceptedAt == null && i.CancelledAt == null).ToListAsync(ct);
        foreach (var previous in pending)
        {
            previous.Cancel(now);
        }

        var token = TokenService.NewOpaqueToken();
        var establishmentName = await db.Establishments.AsNoTracking().Where(e => e.Id == resource.EstablishmentId).Select(e => e.Name).FirstAsync(ct);
        var web = authOptions.Value.WebBaseUrl.TrimEnd('/');
        var link = $"{web}/team/invitation?token={Uri.EscapeDataString(token)}";
        var message = new EmailMessage(
            address,
            $"Invitation à rejoindre {establishmentName} — Keke Beauty",
            $"Bonjour,\n\n{establishmentName} vous invite à rejoindre son équipe sur Keke Beauty.\n\n"
            + "Pour accepter, connectez-vous avec cette adresse e-mail (créez d'abord un compte avec elle si vous n'en avez pas), "
            + $"puis ouvrez le lien suivant. Il est valable 7 jours :\n{link}\n\n"
            + "Si vous ne vous attendiez pas à cette invitation, ignorez ce message.\n\n— L'équipe Keke Beauty");

        if (!await email.TrySendAsync(message, ct))
        {
            return Result.Failure(InvitationNotSent);
        }

        db.TeamInvitations.Add(TeamInvitation.Create(resource.EstablishmentId, resource.Id, address, TokenService.Hash(token), now, Validity));
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<TeamInvitationDto>>> PendingAsync(Guid ownerId, Guid establishmentId, CancellationToken ct)
    {
        if (!await Owns(ownerId, establishmentId, ct))
        {
            return Result.Failure<IReadOnlyList<TeamInvitationDto>>(PartnerErrors.NotFound);
        }

        var now = time.GetUtcNow();
        var invitations = await db.TeamInvitations.AsNoTracking()
            .Where(i => i.EstablishmentId == establishmentId && i.AcceptedAt == null && i.CancelledAt == null && i.ExpiresAt > now)
            .OrderBy(i => i.CreatedAt)
            .Select(i => new TeamInvitationDto(i.Id, i.ResourceId, i.Email, i.ExpiresAt))
            .ToListAsync(ct);
        return Result.Success<IReadOnlyList<TeamInvitationDto>>(invitations);
    }

    public async Task<Result> CancelAsync(Guid ownerId, Guid establishmentId, Guid invitationId, CancellationToken ct)
    {
        if (!await Owns(ownerId, establishmentId, ct))
        {
            return Result.Failure(PartnerErrors.NotFound);
        }

        var invitation = await db.TeamInvitations.FirstOrDefaultAsync(
            i => i.Id == invitationId && i.EstablishmentId == establishmentId && i.AcceptedAt == null && i.CancelledAt == null, ct);
        if (invitation is null)
        {
            return Result.Failure(InvitationNotFound);
        }

        invitation.Cancel(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ───────── Invitee ─────────

    /// <summary>Links the resource to the signed-in account when the token is valid, pending, unexpired and sent to that account's e-mail.</summary>
    public async Task<Result<TeamInvitationAcceptedDto>> AcceptAsync(Guid userId, string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return Result.Failure<TeamInvitationAcceptedDto>(InvitationNotFound);
        }

        var now = time.GetUtcNow();
        var invitation = await db.TeamInvitations.AsNoTracking().FirstOrDefaultAsync(i => i.TokenHash == TokenService.Hash(token), ct);
        if (invitation is null)
        {
            return Result.Failure<TeamInvitationAcceptedDto>(InvitationNotFound);
        }

        if (invitation.AcceptedAt is not null || invitation.CancelledAt is not null)
        {
            return Result.Failure<TeamInvitationAcceptedDto>(InvitationNotPending);
        }

        if (invitation.ExpiresAt <= now)
        {
            return Result.Failure<TeamInvitationAcceptedDto>(InvitationExpired);
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.DeletedAt == null, ct);
        if (user is null)
        {
            return Result.Failure<TeamInvitationAcceptedDto>(AccountNotFound);
        }

        if (!string.Equals(user.Email, invitation.Email, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<TeamInvitationAcceptedDto>(WrongAccount);
        }

        if (!IsEligible(user))
        {
            return Result.Failure<TeamInvitationAcceptedDto>(NotEligible);
        }

        var resource = await db.Resources.FirstOrDefaultAsync(r => r.Id == invitation.ResourceId && r.EstablishmentId == invitation.EstablishmentId, ct);
        if (resource is null)
        {
            return Result.Failure<TeamInvitationAcceptedDto>(ResourceNotFound);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // The conditional update is the single-use gate: a concurrent second accept matches no row and is refused.
        var claimed = await db.TeamInvitations
            .Where(i => i.Id == invitation.Id && i.AcceptedAt == null && i.CancelledAt == null && i.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.AcceptedAt, now), ct);
        if (claimed == 0)
        {
            return Result.Failure<TeamInvitationAcceptedDto>(InvitationNotPending);
        }

        var previous = resource.UserId;
        resource.UserId = user.Id;
        if (!user.Roles.Contains(AppRoles.PartnerStaff))
        {
            user.SetRoles(user.Roles.Append(AppRoles.PartnerStaff));
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        if (previous is { } replaced && replaced != user.Id)
        {
            await TeamService.DropStaffRoleIfUnusedAsync(db, replaced, ct);
        }

        return Result.Success(new TeamInvitationAcceptedDto(resource.EstablishmentId, resource.Id));
    }

    /// <summary>Same rule as before the invitation flow: an active account that is neither a salon owner nor an administrator.</summary>
    public static bool IsEligible(User user) =>
        user.Status == UserStatus.Active && !user.Roles.Any(role => role == AppRoles.PartnerOwner || AppRoles.AllAdminRoles.Contains(role));

    private Task<bool> Owns(Guid ownerId, Guid establishmentId, CancellationToken ct) =>
        PartnerSupport.OwnedBy(db, ownerId, establishmentId).AnyAsync(ct);
}
