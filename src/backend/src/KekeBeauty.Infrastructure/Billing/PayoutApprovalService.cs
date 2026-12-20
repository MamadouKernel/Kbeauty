using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Modules.Billing.Domain;
using KekeBeauty.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace KekeBeauty.Infrastructure.Billing;

public sealed record PayoutApprovalDto(
    Guid Id,
    Guid? EstablishmentId,
    string EstablishmentName,
    string? CollaboratorName,
    decimal Amount,
    string Kind,
    string Status,
    Guid RequestedBy,
    DateTimeOffset RequestedAt,
    Guid? DecidedBy,
    DateTimeOffset? DecidedAt,
    string? Reason,
    bool Forced,
    bool CanDecide);

public sealed record PayoutRejectionInput(string? Reason);

/// <summary>A payout request: the payout itself when it was below the threshold, otherwise the request now waiting for a second admin.</summary>
public sealed record PayoutRequestOutcome(PayoutDto? Payout, PayoutApprovalDto? Request);

/// <summary>A global run: its report when it was below the threshold, otherwise the request now waiting for a second admin.</summary>
public sealed record PayoutRunOutcome(ManualPayoutRunReport? Report, PayoutApprovalDto? Request);

/// <summary>
/// Two-person approval (AD-E3). A manual payout or a global run whose amount reaches <c>payouts.approval_threshold</c> is recorded as a pending
/// request instead of moving money; a different admin (AdminAccountant or SuperAdmin) approves it, and the payout runs once, or rejects it with a reason.
/// The daily automatic run does not go through here.
/// </summary>
public sealed class PayoutApprovalService(
    KekeBeautyDbContext db,
    PayoutService payouts,
    CollaboratorPayoutService collaborators,
    PayoutSettingsService settings,
    TimeProvider time)
{
    /// <summary>
    /// Opens a request for every balance the daily run must not pay on its own: an establishment's at or above <c>payouts.approval_threshold</c>,
    /// a collaborator's at or above <c>payouts.collaborator_approval_threshold</c>. A balance that already has a pending request is left alone.
    /// Returns how many requests were opened.
    /// </summary>
    public async Task<int> RequestHeldAsync(CancellationToken ct)
    {
        var current = await settings.GetAsync(ct);
        if (!current.Enabled)
        {
            return 0;
        }

        return await RequestHeldEstablishmentsAsync(current, ct) + await RequestHeldCollaboratorsAsync(current, ct);
    }

    private async Task<int> RequestHeldEstablishmentsAsync(PayoutSettingsDto current, CancellationToken ct)
    {
        var opened = 0;
        foreach (var establishmentId in await payouts.DueEstablishmentIdsAsync(ct))
        {
            var amount = await payouts.ProjectedEstablishmentAmountAsync(establishmentId, ct);
            if (!PayoutApprovalRules.RequiresApproval(amount, current.ApprovalThreshold))
            {
                continue;
            }

            var request = await AddRequestAsync(AdminContext.System, PayoutApprovalKind.Manual, establishmentId, amount, false, null, null, ct);
            if (request.IsSuccess)
            {
                opened++;
            }
        }

        return opened;
    }

    private async Task<int> RequestHeldCollaboratorsAsync(PayoutSettingsDto current, CancellationToken ct)
    {
        var policy = PayoutRules.Automatic(current.MinimumAmount, current.RetentionHours, time.GetUtcNow());
        var opened = 0;
        foreach (var due in await collaborators.ProjectedDueAsync(policy, ct))
        {
            // Under the minimum nothing is paid and the amount carries over: there is nothing to approve yet.
            if (!PayoutRules.MeetsMinimum(due.Amount, policy.Minimum) || !PayoutApprovalRules.RequiresApproval(due.Amount, current.CollaboratorApprovalThreshold))
            {
                continue;
            }

            var request = await AddRequestAsync(AdminContext.System, PayoutApprovalKind.CollaboratorRun, due.EstablishmentId, due.Amount, false, null, due.UserId, ct);
            if (request.IsSuccess)
            {
                opened++;
            }
        }

        return opened;
    }

    /// <summary>One establishment's payout: paid at once below the threshold, otherwise requested.</summary>
    public async Task<Result<PayoutRequestOutcome>> PayEstablishmentAsync(AdminContext admin, Guid establishmentId, CancellationToken ct)
    {
        var current = await settings.GetAsync(ct);
        if (!current.Enabled)
        {
            return Result.Failure<PayoutRequestOutcome>(PayoutErrors.Disabled);
        }

        var amount = await payouts.ProjectedEstablishmentAmountAsync(establishmentId, ct);
        if (!PayoutApprovalRules.RequiresApproval(amount, current.ApprovalThreshold))
        {
            var paid = await payouts.PayAsync(admin, establishmentId, ct);
            return paid.IsSuccess
                ? Result.Success(new PayoutRequestOutcome(paid.Value, null))
                : Result.Failure<PayoutRequestOutcome>(paid.Error);
        }

        var destination = await payouts.CheckDestinationAsync(establishmentId, ct);
        if (destination.IsFailure)
        {
            return Result.Failure<PayoutRequestOutcome>(destination.Error);
        }

        var requested = await AddRequestAsync(admin, PayoutApprovalKind.Manual, establishmentId, amount, forced: false, forceReason: null, collaboratorUserId: null, ct);
        if (requested.IsFailure)
        {
            return Result.Failure<PayoutRequestOutcome>(requested.Error);
        }

        return Result.Success(new PayoutRequestOutcome(null, await DtoAsync(requested.Value.Id, admin.ActorId, ct)));
    }

    /// <summary>The global run: run at once when its total is below the threshold, otherwise requested as a whole.</summary>
    public async Task<Result<PayoutRunOutcome>> RunAsync(AdminContext admin, ManualRunInput input, CancellationToken ct)
    {
        var refusal = ManualPayoutRules.ValidateForce(admin, input);
        if (refusal is not null)
        {
            return Result.Failure<PayoutRunOutcome>(refusal);
        }

        var current = await settings.GetAsync(ct);
        var total = current.Enabled ? await payouts.ProjectedRunTotalAsync(input, ct) : 0;
        if (!PayoutApprovalRules.RequiresApproval(total, current.ApprovalThreshold))
        {
            var run = await payouts.RunManualAsync(admin, input, ct);
            return run.IsSuccess
                ? Result.Success(new PayoutRunOutcome(run.Value, null))
                : Result.Failure<PayoutRunOutcome>(run.Error);
        }

        var forceReason = input.Force ? AdminErrors.CleanReason(input.Reason) : null;
        var requested = await AddRequestAsync(admin, PayoutApprovalKind.GlobalRun, null, total, input.Force, forceReason, collaboratorUserId: null, ct);
        if (requested.IsFailure)
        {
            return Result.Failure<PayoutRunOutcome>(requested.Error);
        }

        return Result.Success(new PayoutRunOutcome(null, await DtoAsync(requested.Value.Id, admin.ActorId, ct)));
    }

    public async Task<IReadOnlyList<PayoutApprovalDto>> PendingAsync(AdminContext admin, CancellationToken ct)
    {
        var rows = await db.PayoutApprovalRequests.AsNoTracking()
            .Where(r => r.Status == PayoutApprovalStatus.Pending)
            .OrderBy(r => r.RequestedAt).Take(100).ToListAsync(ct);
        return await ToDtosAsync(rows, admin.ActorId, ct);
    }

    /// <summary>
    /// Approves a pending request and runs its payout. The status moves Pending to Approved in one conditional update, so only one approval can win;
    /// if the payout itself is refused, the request goes back to Pending and nothing is left half-approved.
    /// </summary>
    public async Task<Result<PayoutApprovalDto>> ApproveAsync(AdminContext approver, Guid requestId, CancellationToken ct)
    {
        var request = await db.PayoutApprovalRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            return Result.Failure<PayoutApprovalDto>(PayoutApprovalErrors.NotFound);
        }

        var refusal = PayoutApprovalRules.CanApprove(request.Status, request.RequestedBy, approver.ActorId);
        if (refusal is null && request.Kind == PayoutApprovalKind.GlobalRun)
        {
            refusal = ManualPayoutRules.ValidateForce(approver, new ManualRunInput(request.Forced, request.ForceReason));
        }

        if (refusal is not null)
        {
            return Result.Failure<PayoutApprovalDto>(refusal);
        }

        if (!await ClaimAsync(requestId, approver, ct))
        {
            return Result.Failure<PayoutApprovalDto>(AdminErrors.InvalidTransition);
        }

        var error = await ExecuteAsync(approver, request, ct);
        if (error is not null)
        {
            await ReleaseClaimAsync(requestId, approver, ct);
            return Result.Failure<PayoutApprovalDto>(error);
        }

        Audit.Add(db, approver, time, "payout.approval.approve", "PayoutApproval", requestId, new { kind = request.Kind.ToString(), request.EstablishmentId, request.CollaboratorUserId, request.Amount, requestedBy = request.RequestedBy });
        await db.SaveChangesAsync(ct);
        return Result.Success(await DtoAsync(requestId, approver.ActorId, ct));
    }

    /// <summary>Ends a pending request with a mandatory reason. Nothing is paid. The requester may withdraw their own request this way.</summary>
    public async Task<Result<PayoutApprovalDto>> RejectAsync(AdminContext admin, Guid requestId, PayoutRejectionInput input, CancellationToken ct)
    {
        var reason = AdminErrors.CleanReason(input.Reason);
        if (reason is null)
        {
            return Result.Failure<PayoutApprovalDto>(AdminErrors.ReasonRequired);
        }

        if (!await db.PayoutApprovalRequests.AsNoTracking().AnyAsync(r => r.Id == requestId, ct))
        {
            return Result.Failure<PayoutApprovalDto>(PayoutApprovalErrors.NotFound);
        }

        var rejected = await db.PayoutApprovalRequests.Where(r => r.Id == requestId && r.Status == PayoutApprovalStatus.Pending)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, PayoutApprovalStatus.Rejected)
                .SetProperty(r => r.DecidedBy, (Guid?)admin.ActorId)
                .SetProperty(r => r.DecidedAt, (DateTimeOffset?)time.GetUtcNow())
                .SetProperty(r => r.Reason, reason), ct);
        if (rejected == 0)
        {
            return Result.Failure<PayoutApprovalDto>(AdminErrors.InvalidTransition);
        }

        Audit.Add(db, admin, time, "payout.approval.reject", "PayoutApproval", requestId, new { reason });
        await db.SaveChangesAsync(ct);
        return Result.Success(await DtoAsync(requestId, admin.ActorId, ct));
    }

    private async Task<Result<PayoutApprovalRequest>> AddRequestAsync(AdminContext admin, PayoutApprovalKind kind, Guid? establishmentId, decimal amount, bool forced, string? forceReason, Guid? collaboratorUserId, CancellationToken ct)
    {
        // The duplicate check and the insert run under one lock, so two admins cannot each open a request for the same payout.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(establishmentId, ct);

        var pending = db.PayoutApprovalRequests.Where(r => r.Status == PayoutApprovalStatus.Pending && r.Kind == kind);
        if (establishmentId is { } id)
        {
            pending = pending.Where(r => r.EstablishmentId == id);
        }

        if (collaboratorUserId is { } userId)
        {
            pending = pending.Where(r => r.CollaboratorUserId == userId);
        }

        if (await pending.AnyAsync(ct))
        {
            return Result.Failure<PayoutApprovalRequest>(PayoutApprovalErrors.AlreadyPending);
        }

        var request = new PayoutApprovalRequest
        {
            EstablishmentId = establishmentId,
            CollaboratorUserId = collaboratorUserId,
            Amount = amount,
            Kind = kind,
            RequestedBy = admin.ActorId,
            RequestedAt = time.GetUtcNow(),
            Forced = forced,
            ForceReason = forceReason,
        };
        db.PayoutApprovalRequests.Add(request);
        Audit.Add(db, admin, time, "payout.approval.request", "PayoutApproval", request.Id, new { kind = kind.ToString(), establishmentId, collaboratorUserId, amount, forced, reason = forceReason });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result.Success(request);
    }

    private Task<int> LockAsync(Guid? establishmentId, CancellationToken ct) => establishmentId is { } id
        ? EstablishmentLock.AcquireAsync(db, id, ct)
        : db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended('payout-global-run', 0))", ct);

    private async Task<bool> ClaimAsync(Guid requestId, AdminContext approver, CancellationToken ct) =>
        await db.PayoutApprovalRequests
            .Where(r => r.Id == requestId && r.Status == PayoutApprovalStatus.Pending && r.RequestedBy != approver.ActorId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, PayoutApprovalStatus.Approved)
                .SetProperty(r => r.DecidedBy, (Guid?)approver.ActorId)
                .SetProperty(r => r.DecidedAt, (DateTimeOffset?)time.GetUtcNow()), ct) == 1;

    private async Task ReleaseClaimAsync(Guid requestId, AdminContext approver, CancellationToken ct) =>
        await db.PayoutApprovalRequests
            .Where(r => r.Id == requestId && r.Status == PayoutApprovalStatus.Approved && r.DecidedBy == approver.ActorId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, PayoutApprovalStatus.Pending)
                .SetProperty(r => r.DecidedBy, (Guid?)null)
                .SetProperty(r => r.DecidedAt, (DateTimeOffset?)null), ct);

    /// <summary>Runs the approved payout. Returns the error when the money did not move, null when it did (or when there was nothing to pay).</summary>
    private async Task<Error?> ExecuteAsync(AdminContext approver, PayoutApprovalRequest request, CancellationToken ct)
    {
        // The second admin approved an amount, not whatever the balance has become: more than that needs a new request. Less is paid.
        // ponytail: read then pay, not under one lock; a payment landing in between is paid with the approved ones (seconds-wide window).
        var current = await CurrentAmountAsync(request, ct);
        if (current > request.Amount)
        {
            return PayoutApprovalErrors.AmountChanged(request.Amount, current);
        }

        if (request.Kind == PayoutApprovalKind.CollaboratorRun)
        {
            var paid = await collaborators.PayApprovedAsync(approver, request.EstablishmentId!.Value, request.CollaboratorUserId!.Value, ct);
            return paid.IsSuccess ? null : paid.Error;
        }

        if (request.Kind == PayoutApprovalKind.Manual)
        {
            var paid = await payouts.PayAsync(approver, request.EstablishmentId!.Value, ct);
            return paid.IsSuccess ? null : paid.Error;
        }

        var run = await payouts.RunManualAsync(approver, new ManualRunInput(request.Forced, request.ForceReason), ct);
        return run.IsSuccess ? null : run.Error;
    }

    private async Task<decimal> CurrentAmountAsync(PayoutApprovalRequest request, CancellationToken ct) => request.Kind switch
    {
        PayoutApprovalKind.CollaboratorRun => await collaborators.ProjectedAmountAsync(request.EstablishmentId!.Value, request.CollaboratorUserId!.Value, ct),
        PayoutApprovalKind.Manual => await payouts.ProjectedEstablishmentAmountAsync(request.EstablishmentId!.Value, ct),
        _ => await payouts.ProjectedRunTotalAsync(new ManualRunInput(request.Forced, request.ForceReason), ct),
    };

    private async Task<PayoutApprovalDto> DtoAsync(Guid requestId, Guid viewer, CancellationToken ct)
    {
        var request = await db.PayoutApprovalRequests.AsNoTracking().FirstAsync(r => r.Id == requestId, ct);
        return (await ToDtosAsync([request], viewer, ct))[0];
    }

    private async Task<IReadOnlyList<PayoutApprovalDto>> ToDtosAsync(IReadOnlyCollection<PayoutApprovalRequest> rows, Guid viewer, CancellationToken ct)
    {
        var establishmentIds = rows.Where(r => r.EstablishmentId is not null).Select(r => r.EstablishmentId!.Value).Distinct().ToList();
        var userIds = rows.Where(r => r.CollaboratorUserId is not null).Select(r => r.CollaboratorUserId!.Value).Distinct().ToList();
        var establishments = await db.Establishments.AsNoTracking().Where(e => establishmentIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Name, ct);
        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim(), ct);
        return rows.Select(r => Map(
            r,
            r.EstablishmentId is { } id ? establishments.GetValueOrDefault(id, string.Empty) : string.Empty,
            r.CollaboratorUserId is { } userId ? people.GetValueOrDefault(userId, "Collaboratrice") : null,
            viewer)).ToList();
    }

    private static PayoutApprovalDto Map(PayoutApprovalRequest r, string establishmentName, string? collaboratorName, Guid viewer) => new(
        r.Id, r.EstablishmentId, establishmentName, collaboratorName, r.Amount, r.Kind.ToString(), r.Status.ToString(), r.RequestedBy, r.RequestedAt,
        r.DecidedBy, r.DecidedAt, r.Reason, r.Forced, CanDecide: r.RequestedBy != viewer);
}
