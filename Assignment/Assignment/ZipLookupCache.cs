namespace Assignment;

public sealed class ZipLookupCache
{
    private readonly IZipLookup _lookup;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, LookupEntry> _entries = [];
    private int _hits;
    private int _misses;

    public ZipLookupCache(IZipLookup lookup)
    {
        _lookup = lookup ?? throw new ArgumentNullException(nameof(lookup));
    }

    public int Hits => Volatile.Read(ref _hits);
    public int Misses => Volatile.Read(ref _misses);

    public Task<Location> GetAsync(
        string zipCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipCode, nameof(zipCode));

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromException<Location>(
                new OperationCanceledException(cancellationToken));
        }

        LookupEntry entry;
        bool startLookup;

        lock (_lock)
        {
            if (_entries.TryGetValue(zipCode, out entry!))
            {
                Interlocked.Increment(ref _hits);
                startLookup = false;
            }
            else
            {
                entry = new LookupEntry();
                _entries.Add(zipCode, entry);
                Interlocked.Increment(ref _misses);
                startLookup = true;
            }
        }

        if (startLookup)
        {
            _ = StartLookupAsync(zipCode, entry);
        }

        return cancellationToken.CanBeCanceled
            ? WaitForCallerAsync(entry.Task, cancellationToken)
            : entry.Task;
    }

    private static async Task<Location> WaitForCallerAsync(
        Task<Location> sharedTask,
        CancellationToken cancellationToken)
    {
        try
        {
            return await sharedTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    private async Task StartLookupAsync(string zipCode, LookupEntry entry)
    {
        try
        {
            Task<Location> lookupTask = _lookup.LookupAsync(zipCode, CancellationToken.None);
            Location location = await lookupTask.ConfigureAwait(false);

            entry.TrySetResult(location);
        }
        catch (Exception exception)
        {
            lock (_lock)
            {
                if (ReferenceEquals(_entries.GetValueOrDefault(zipCode), entry))
                {
                    _entries.Remove(zipCode);
                }
            }

            entry.TrySetException(exception);
        }
    }

    private sealed class LookupEntry
    {
        private readonly TaskCompletionSource<Location> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Location> Task => _completion.Task;

        public void TrySetResult(Location location)
        {
            _completion.TrySetResult(location);
        }

        public void TrySetException(Exception exception)
        {
            _completion.TrySetException(exception);
        }
    }
}
