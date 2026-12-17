using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KekeBeauty.Modules.Identity.Application;

/// <summary>
/// Handles "forgotten password" requests after the answer has left. Looking the account up and talking to the mail relay takes
/// seconds, and only when the account exists: doing it within the request would tell a stranger which addresses have an account.
/// </summary>
// ponytail: in memory, so a crash loses the pending requests (the person asks again); use a table if that ever matters.
public sealed class PasswordResetQueue(IServiceScopeFactory scopes, ILogger<PasswordResetQueue> logger) : BackgroundService
{
    private const int Capacity = 1000;

    private readonly Channel<string> _addresses = Channel.CreateBounded<string>(Capacity);

    public void Enqueue(string? emailAddress)
    {
        // The format says nothing about the account, and it bounds what is kept in memory.
        var address = AuthService.NormalizeEmail(emailAddress);
        if (PasswordRules.IsValidEmail(address) && !_addresses.Writer.TryWrite(address))
        {
            logger.LogWarning("Password reset request dropped: {Capacity} requests are already waiting", Capacity);
        }
    }

    /// <summary>Lets the waiting requests finish, within the shutdown time of the host.</summary>
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _addresses.Writer.TryComplete();
        return base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var address in _addresses.Reader.ReadAllAsync(CancellationToken.None))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<AuthService>().SendPasswordResetAsync(address, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "A password reset request could not be handled");
            }
        }
    }
}
