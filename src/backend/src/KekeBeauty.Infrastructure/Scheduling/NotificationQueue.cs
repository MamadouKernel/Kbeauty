using KekeBeauty.Modules.Identity.Application;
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

/// <summary>Sends the outside messages after the answer has left: a booking must not wait for two e-mails.</summary>
public sealed class NotificationQueue(IServiceScopeFactory scopes, ILogger<NotificationQueue> logger)
    : BackgroundQueue<OutgoingNotification>(scopes, logger, capacity: 10_000, parallelism: 4)
{
    public void Enqueue(OutgoingNotification notification) => Add(notification);

    protected override Task HandleAsync(IServiceProvider services, OutgoingNotification item) =>
        services.GetRequiredService<NotificationService>().DeliverAsync(item, CancellationToken.None);
}
