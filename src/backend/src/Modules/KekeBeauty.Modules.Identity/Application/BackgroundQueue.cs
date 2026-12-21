using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KekeBeauty.Modules.Identity.Application;

/// <summary>Work done after the answer has left, so nobody waits for a mail relay or another outside service.</summary>
// ponytail: in memory, so a crash loses what is still waiting. NotificationQueue keeps its messages in a table and only passes ids
// here; PasswordResetQueue does not (the person sees no mail and asks again).
public abstract class BackgroundQueue<T>(IServiceScopeFactory scopes, ILogger logger, int capacity, int parallelism) : BackgroundService
{
    private readonly Channel<T> _items = Channel.CreateBounded<T>(capacity);
    private int _pending;

    /// <summary>Items waiting or being handled.</summary>
    public int Pending => Volatile.Read(ref _pending);

    protected void Add(T item)
    {
        Interlocked.Increment(ref _pending);
        if (!_items.Writer.TryWrite(item))
        {
            Interlocked.Decrement(ref _pending);
            logger.LogError("{Queue} is full or stopping: an item was dropped ({Capacity} at most can wait)", GetType().Name, capacity);
        }
    }

    protected abstract Task HandleAsync(IServiceProvider services, T item);

    /// <summary>Lets the waiting items finish, within the shutdown time of the host.</summary>
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _items.Writer.TryComplete();
        return base.StopAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Parallel.ForEachAsync(_items.Reader.ReadAllAsync(CancellationToken.None), new ParallelOptions { MaxDegreeOfParallelism = parallelism }, async (item, _) =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await HandleAsync(scope.ServiceProvider, item);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{Queue} could not handle an item", GetType().Name);
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        });
}
