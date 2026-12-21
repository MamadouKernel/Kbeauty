using System.Text.Json;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Modules.Identity.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KekeBeauty.Infrastructure.Scheduling;

/// <summary>One message to deliver outside the application (push, e-mail, WhatsApp, SMS).</summary>
public sealed record OutgoingNotification(
    Guid UserId,
    string TemplateCode,
    string Title,
    string Body,
    string? Phone,
    IReadOnlyDictionary<string, string>? Variables,
    bool IsReminder,
    DateTimeOffset CreatedAt);

/// <summary>
/// Sends the outside messages after the answer has left: a booking must not wait for two e-mails. Each message waits in
/// <c>notifications.outbox</c>; this queue only carries its id, so a crash or a restart loses nothing
/// (<see cref="NotificationOutboxMaintenance"/> picks the rest up). A server takes a message for <see cref="Lease"/> before
/// sending it, so two servers never send the same one at once. A crash in the middle of a send may send it again: better twice than never.
/// </summary>
public sealed class NotificationQueue(IServiceScopeFactory scopes, TimeProvider time, ILogger<NotificationQueue> logger)
    : BackgroundQueue<Guid>(scopes, logger, capacity: 10_000, parallelism: 4)
{
    /// <summary>Far longer than a send takes, retries included.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);

    /// <summary>A message still waiting this long after it was saved is taken as lost from memory (a stop, a crash).</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(1);

    public const int MaxAttempts = 5;
    private const int RecoverBatch = 1000;

    public static string Serialize(OutgoingNotification notification) => JsonSerializer.Serialize(notification);

    public void Enqueue(Guid outboxId) => Add(outboxId);

    /// <summary>Puts back in the queue the messages nobody is handling. Returns how many.</summary>
    public async Task<int> RecoverAsync(KekeBeautyDbContext db, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var waitedSince = now - Grace;
        var ids = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.LockedUntil == null ? m.CreatedAt < waitedSince : m.LockedUntil < now)
            .OrderBy(m => m.CreatedAt).Select(m => m.Id).Take(RecoverBatch).ToListAsync(ct);
        foreach (var id in ids)
        {
            Add(id);
        }

        return ids.Count;
    }

    protected override async Task HandleAsync(IServiceProvider services, Guid id)
    {
        var db = services.GetRequiredService<KekeBeautyDbContext>();
        var now = time.GetUtcNow();
        var lockedUntil = now + Lease;
        var taken = await db.OutboxMessages
            .Where(m => m.Id == id && (m.LockedUntil == null || m.LockedUntil < now))
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.LockedUntil, lockedUntil).SetProperty(m => m.Attempts, m => m.Attempts + 1));
        if (taken == 0)
        {
            return; // sent already, or another server has it
        }

        var message = await db.OutboxMessages.AsNoTracking().FirstAsync(m => m.Id == id);
        if (message.Attempts > MaxAttempts)
        {
            services.GetRequiredService<ILogger<NotificationQueue>>()
                .LogError("Outside message {OutboxId} given up after {Attempts} attempts", id, MaxAttempts);
        }
        else
        {
            var notification = JsonSerializer.Deserialize<OutgoingNotification>(message.Payload)
                ?? throw new InvalidOperationException($"Outbox message {id} is empty.");
            await services.GetRequiredService<NotificationService>().DeliverAsync(notification, CancellationToken.None);
        }

        await db.OutboxMessages.Where(m => m.Id == id).ExecuteDeleteAsync();
    }
}

/// <summary>Every minute, and at start-up, sends what a stop or a crash left waiting in <c>notifications.outbox</c>.</summary>
public sealed class NotificationOutboxMaintenance(
    IServiceScopeFactory scopes,
    NotificationQueue queue,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<NotificationOutboxMaintenance> logger) : MaintenanceWorker(time, configuration, logger, "Outbox", TimeSpan.FromMinutes(1))
{
    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await queue.RecoverAsync(scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>(), cancellationToken);
    }
}
