using System.Threading.Channels;

namespace HamQso.UdpIngest.Ingest;

/// <summary>
/// A call to the backend that is not worth a retry (the "old or wrong port" alert, the F314 sample): queued in a
/// bounded line by the packet handler, which never waits, and sent once in the background. No spool and no retry:
/// what is still in line when the server stops is lost.
/// </summary>
internal abstract class OneShotSender<T>(int capacity) : BackgroundService
{
    private readonly Channel<T> line = Channel.CreateBounded<T>(
        new BoundedChannelOptions(capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public int Waiting => line.Reader.Count;

    /// <summary>False when the line is full: the caller says what that means.</summary>
    protected bool TryAdd(T item) => line.Writer.TryWrite(item);

    internal bool TryTake(out T item) => line.Reader.TryRead(out item!);

    internal abstract Task SendAsync(T item, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var item in line.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await SendAsync(item, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping: what is still in line is lost, as these calls allow.
        }
    }
}
