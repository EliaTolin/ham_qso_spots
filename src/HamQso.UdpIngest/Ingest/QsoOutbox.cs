namespace HamQso.UdpIngest.Ingest;

/// <summary>
/// The QSO read and not yet answered by the backend, oldest first, at most <see cref="IngestOptions.MaxPending"/>.
/// The sender takes the oldest and removes it only once the backend answered (<see cref="QsoSender"/>).
/// </summary>
internal sealed class QsoOutbox(IngestOptions options) : IDisposable
{
    private readonly Lock gate = new();
    private readonly Queue<PendingQso> queue = new();
    private readonly SemaphoreSlim signal = new(0);

    public int Count
    {
        get
        {
            lock (gate) return queue.Count;
        }
    }

    /// <summary>False when full: the QSO is not taken (the caller counts it as dropped).</summary>
    public bool TryAdd(PendingQso qso)
    {
        lock (gate)
        {
            if (queue.Count >= options.MaxPending) return false;
            queue.Enqueue(qso);
        }
        signal.Release();
        return true;
    }

    public bool TryPeek(out PendingQso qso)
    {
        lock (gate) return queue.TryPeek(out qso!);
    }

    /// <summary>Removes the oldest, when it is still <paramref name="qso"/>.</summary>
    public void Remove(PendingQso qso)
    {
        lock (gate)
        {
            if (queue.TryPeek(out var head) && ReferenceEquals(head, qso)) queue.Dequeue();
        }
    }

    /// <summary>
    /// Moves the oldest, when it is still <paramref name="qso"/>, to the end of the line: a QSO the backend keeps
    /// failing on must not hold up the ones behind it. It is never dropped.
    /// </summary>
    public void MoveToBack(PendingQso qso)
    {
        lock (gate)
        {
            if (queue.Count > 1 && queue.TryPeek(out var head) && ReferenceEquals(head, qso)) queue.Enqueue(queue.Dequeue());
        }
    }

    public PendingQso[] Snapshot()
    {
        lock (gate) return [.. queue];
    }

    /// <summary>Waits until something is added (or the time passes).</summary>
    public async Task WaitAsync(TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        using var delay = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, delay.Token);
        try
        {
            await signal.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }
    }

    public void Dispose() => signal.Dispose();
}
