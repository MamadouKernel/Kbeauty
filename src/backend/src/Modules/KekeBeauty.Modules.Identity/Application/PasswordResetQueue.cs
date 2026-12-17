using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KekeBeauty.Modules.Identity.Application;

/// <summary>
/// Handles "forgotten password" requests after the answer has left. Looking the account up and talking to the mail relay takes
/// seconds, and only when the account exists: doing it within the request would tell a stranger which addresses have an account.
/// </summary>
public sealed class PasswordResetQueue(IServiceScopeFactory scopes, ILogger<PasswordResetQueue> logger)
    : BackgroundQueue<string>(scopes, logger, capacity: 1000, parallelism: 2)
{
    public void Enqueue(string? emailAddress)
    {
        // The format says nothing about the account, and it bounds what is kept in memory.
        var address = AuthService.NormalizeEmail(emailAddress);
        if (PasswordRules.IsValidEmail(address))
        {
            Add(address);
        }
    }

    protected override Task HandleAsync(IServiceProvider services, string item) =>
        services.GetRequiredService<AuthService>().SendPasswordResetAsync(item, CancellationToken.None);
}
