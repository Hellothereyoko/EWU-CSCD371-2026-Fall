namespace Assignment.Tests;

[TestClass]
public class ZipLookupCacheTests
{
    [TestMethod]
    public async Task ConcurrentCallsForOneZipStartOnlyOneLookup()
    {
        GatedZipLookup lookup = new();
        ZipLookupCache cache = new(lookup);

        Task<Location> first = cache.GetAsync("99163");
        Task<Location> second = cache.GetAsync("99163");

        await lookup.Started("99163");
        Assert.AreEqual(1, lookup.CallCount("99163"));

        Location expected = new("Cheney", "WA");
        lookup.Complete("99163", expected);

        Location[] results = await Task.WhenAll(first, second);
        Assert.AreEqual(expected, results[0]);
        Assert.AreEqual(expected, results[1]);
    }

    [TestMethod]
    public async Task DifferentZipsDoNotWaitForEachOther()
    {
        GatedZipLookup lookup = new();
        ZipLookupCache cache = new(lookup);

        Task<Location> first = cache.GetAsync("99163");
        Task<Location> second = cache.GetAsync("98004");

        await lookup.Started("99163");
        await lookup.Started("98004");

        lookup.Complete("99163", new Location("Cheney", "WA"));
        Location result = await first;

        Assert.AreEqual("Cheney", result.City);
        Assert.IsFalse(second.IsCompleted);
        lookup.Complete("98004", new Location("Bellevue", "WA"));
        Assert.AreEqual("Bellevue", (await second).City);
    }

    [TestMethod]
    public async Task HitsAndMissesCountInflightAndCachedRequests()
    {
        GatedZipLookup lookup = new();
        ZipLookupCache cache = new(lookup);

        Task<Location> first = cache.GetAsync("99163");
        Task<Location> second = cache.GetAsync("99163");

        Assert.AreEqual(1, cache.Misses);
        Assert.AreEqual(1, cache.Hits);

        lookup.Complete("99163", new Location("Cheney", "WA"));
        await Task.WhenAll(first, second);
        await cache.GetAsync("99163");

        Assert.AreEqual(1, cache.Misses);
        Assert.AreEqual(2, cache.Hits);
        Assert.AreEqual(1, lookup.CallCount("99163"));
    }

    [TestMethod]
    public async Task WaitersReceiveTheSameLookupExceptionInstance()
    {
        GatedZipLookup lookup = new();
        ZipLookupCache cache = new(lookup);
        InvalidOperationException expected = new("Lookup failed");

        Task<Location> first = cache.GetAsync("99163");
        Task<Location> second = cache.GetAsync("99163");
        await lookup.Started("99163");

        lookup.Fail("99163", expected);

        Exception firstException = await CaptureExceptionAsync(first);
        Exception secondException = await CaptureExceptionAsync(second);

        Assert.AreSame(expected, firstException);
        Assert.AreSame(expected, secondException);
        Assert.AreEqual(1, lookup.CallCount("99163"));
    }

    [TestMethod]
    public async Task FailedLookupIsNotCached()
    {
        GatedZipLookup lookup = new();
        ZipLookupCache cache = new(lookup);
        InvalidOperationException expected = new("Lookup failed");

        Task<Location> first = cache.GetAsync("99163");
        await lookup.Started("99163");
        lookup.Fail("99163", expected);
        await CaptureExceptionAsync(first);

        Task<Location> retry = cache.GetAsync("99163");
        await lookup.Started("99163");
        lookup.Complete("99163", new Location("Cheney", "WA"));

        Assert.AreEqual("Cheney", (await retry).City);
        Assert.AreEqual(2, lookup.CallCount("99163"));
    }

    [TestMethod]
    public async Task SynchronouslyThrownLookupIsNotCached()
    {
        InvalidOperationException expected = new("Lookup threw");
        Location result = new("Cheney", "WA");
        ThrowOnceZipLookup lookup = new(expected, result);
        ZipLookupCache cache = new(lookup);

        Exception exception = await CaptureExceptionAsync(cache.GetAsync("99163"));
        Location retryResult = await cache.GetAsync("99163");

        Assert.AreSame(expected, exception);
        Assert.AreEqual(result, retryResult);
        Assert.AreEqual(2, lookup.CallCount);
        Assert.AreEqual(2, cache.Misses);
    }

    [TestMethod]
    public async Task CanceledLookupIsNotCached()
    {
        Location expected = new("Cheney", "WA");
        CancelOnceZipLookup lookup = new(expected);
        ZipLookupCache cache = new(lookup);

        await Assert.ThrowsExactlyAsync<TaskCanceledException>(
            async () => await cache.GetAsync("99163"));
        Location result = await cache.GetAsync("99163");

        Assert.AreEqual(expected, result);
        Assert.AreEqual(2, lookup.CallCount);
        Assert.AreEqual(2, cache.Misses);
    }

    [TestMethod]
    public async Task SynchronousLookupExceptionIsPublishedToWaiters()
    {
        InvalidOperationException expected = new("Lookup threw");
        IZipLookup lookup = new ThrowingZipLookup(expected);
        ZipLookupCache cache = new(lookup);

        Task<Location> first = cache.GetAsync("99163");
        Task<Location> second = cache.GetAsync("99163");

        Exception firstException = await CaptureExceptionAsync(first);
        Exception secondException = await CaptureExceptionAsync(second);

        Assert.AreSame(expected, firstException);
        Assert.AreSame(expected, secondException);
    }

    [TestMethod]
    public async Task CallerCancellationDoesNotCancelOrRemoveSharedLookup()
    {
        GatedZipLookup lookup = new();
        ZipLookupCache cache = new(lookup);
        using CancellationTokenSource cancellation = new();

        Task<Location> survivingCaller = cache.GetAsync("99163");
        Task<Location> canceledCaller = cache.GetAsync("99163", cancellation.Token);
        await lookup.Started("99163");

        cancellation.Cancel();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            async () => await canceledCaller);
        Assert.AreEqual(1, lookup.CallCount("99163"));

        lookup.Complete("99163", new Location("Cheney", "WA"));
        Assert.AreEqual("Cheney", (await survivingCaller).City);
    }

    [TestMethod]
    public async Task AlreadyCanceledRequestDoesNotStartLookup()
    {
        GatedZipLookup lookup = new();
        ZipLookupCache cache = new(lookup);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        Task<Location> task = cache.GetAsync("99163", cancellation.Token);

        await Assert.ThrowsExactlyAsync<TaskCanceledException>(
            async () => await task);
        Assert.IsTrue(task.IsCanceled);
        Assert.AreEqual(0, lookup.CallCount("99163"));
        Assert.AreEqual(0, cache.Misses);
    }

    [TestMethod]
    public void ConstructorAndZipValidationUseCorrectArguments()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new ZipLookupCache(null!));

        ZipLookupCache cache = new(new GatedZipLookup());
        ArgumentException exception =
            Assert.ThrowsExactly<ArgumentException>(() => cache.GetAsync(" "));

        Assert.AreEqual("zipCode", exception.ParamName);
    }

    [TestMethod]
    public async Task StressTestSharesOneLookupPerZipAcrossManyCalls()
    {
        GatedZipLookup lookup = new();
        ZipLookupCache cache = new(lookup);
        string[] zipCodes = ["99163", "98004", "97201", "84101", "10001"];

        Task<Location>[] requests = Enumerable.Range(0, 1000)
            .Select(index => Task.Run(
                () => cache.GetAsync(zipCodes[index % zipCodes.Length])))
            .ToArray();

        await Task.WhenAll(zipCodes.Select(lookup.Started));
        foreach (string zipCode in zipCodes)
        {
            lookup.Complete(zipCode, new Location($"City-{zipCode}", "WA"));
        }

        Location[] results = await Task.WhenAll(requests);

        Assert.AreEqual(zipCodes.Length, lookup.TotalCallCount);
        Assert.AreEqual(1000, cache.Hits + cache.Misses);
        Assert.AreEqual(5, cache.Misses);
        Assert.AreEqual(995, cache.Hits);
    }

    private static async Task<Exception> CaptureExceptionAsync(Task<Location> task)
    {
        try
        {
            await task;
            Assert.Fail("The task was expected to fault.");
            throw new InvalidOperationException("Unreachable.");
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private sealed class ThrowingZipLookup(Exception exception) : IZipLookup
    {
        public Task<Location> LookupAsync(
            string zipCode,
            CancellationToken cancellationToken = default)
        {
            throw exception;
        }
    }

    private sealed class ThrowOnceZipLookup(Exception exception, Location result) : IZipLookup
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public Task<Location> LookupAsync(
            string zipCode,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _callCount) == 1)
            {
                throw exception;
            }

            return Task.FromResult(result);
        }
    }

    private sealed class CancelOnceZipLookup(Location result) : IZipLookup
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public Task<Location> LookupAsync(
            string zipCode,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _callCount) == 1)
            {
                return Task.FromCanceled<Location>(new CancellationToken(canceled: true));
            }

            return Task.FromResult(result);
        }
    }

    private sealed class GatedZipLookup : IZipLookup
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<string, TaskCompletionSource<Location>> _lookups = [];
        private readonly Dictionary<string, TaskCompletionSource<bool>> _started = [];
        private readonly Dictionary<string, int> _callCounts = [];

        public int TotalCallCount
        {
            get
            {
                lock (_lock)
                {
                    return _callCounts.Values.Sum();
                }
            }
        }

        public Task<bool> LookupStarted(string zipCode)
        {
            TaskCompletionSource<bool> started;
            lock (_lock)
            {
                started = GetStarted(zipCode);
            }

            return started.Task;
        }

        public Task<bool> Started(string zipCode)
        {
            return LookupStarted(zipCode);
        }

        public int CallCount(string zipCode)
        {
            lock (_lock)
            {
                return _callCounts.GetValueOrDefault(zipCode);
            }
        }

        public void Complete(string zipCode, Location location)
        {
            TaskCompletionSource<Location> lookup;
            lock (_lock)
            {
                lookup = GetLookup(zipCode);
            }

            lookup.TrySetResult(location);
        }

        public void Fail(string zipCode, Exception exception)
        {
            TaskCompletionSource<Location> lookup;
            lock (_lock)
            {
                lookup = GetLookup(zipCode);
            }

            lookup.TrySetException(exception);
        }

        public Task<Location> LookupAsync(
            string zipCode,
            CancellationToken cancellationToken = default)
        {
            TaskCompletionSource<bool> started;

            lock (_lock)
            {
                _callCounts.TryGetValue(zipCode, out int callCount);
                _callCounts[zipCode] = callCount + 1;
                started = GetStarted(zipCode);
                _lookups[zipCode] = new TaskCompletionSource<Location>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }

            started.TrySetResult(true);
            lock (_lock)
            {
                return _lookups[zipCode].Task;
            }
        }

        private TaskCompletionSource<Location> GetLookup(string zipCode)
        {
            if (!_lookups.TryGetValue(zipCode, out TaskCompletionSource<Location>? lookup))
            {
                lookup = new TaskCompletionSource<Location>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _lookups.Add(zipCode, lookup);
            }

            return lookup;
        }

        private TaskCompletionSource<bool> GetStarted(string zipCode)
        {
            if (!_started.TryGetValue(zipCode, out TaskCompletionSource<bool>? started))
            {
                started = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _started.Add(zipCode, started);
            }

            return started;
        }
    }
}
