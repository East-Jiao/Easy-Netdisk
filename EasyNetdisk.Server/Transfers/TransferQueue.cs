namespace EasyNetdisk.Server;

public sealed record TransferInfo(string Id, string Direction, string Name, long Offset,
    long Total, string State, int Position, long Updated);

/// <summary>One bounded FIFO for both directions. A lease owns exactly one slot until disposed.</summary>
public sealed class TransferQueue(IConfiguration config)
{
    private readonly int _slots = Math.Clamp(config.GetValue("Transfers:Concurrency", 3), 1, 32);
    private readonly int _backlog = Math.Clamp(config.GetValue("Transfers:Backlog", 24), 1, 128);
    private readonly object _gate = new();
    private readonly Dictionary<(string User, string Id), Entry> _entries = [];
    private readonly LinkedList<Entry> _waiting = [];
    private int _active;
    private const int MaxHistory = 512;

    internal sealed class Entry(string user, string id, string direction, string name,
        long start, long total, CancellationToken client)
    {
        public readonly (string User, string Id) Key = (user, id);
        public readonly string Direction = direction;
        public readonly string Name = name;
        public readonly long Total = total;
        public long Offset = start;
        public long Updated = Now();
        public string State = "queued";
        public bool Running;
        public bool Released;
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(client);
    }

    public static string Id(string? value = null)
    {
        if (value == null) return Guid.NewGuid().ToString("N");
        if (value.Length is < 1 or > 64 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            throw new ApiError(400, "Invalid transfer id.");
        return value;
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public async Task<Lease> AcquireAsync(string userId, string id, string direction, string name,
        long offset, long total, CancellationToken client)
    {
        Entry entry;
        lock (_gate)
        {
            if (_entries.TryGetValue((userId, id), out var old) && !old.Released)
                throw new ApiError(409, "Transfer is already active.");
            if (_waiting.Count >= _backlog)
                throw new ApiError(429, "Transfer queue is full. Please retry later.");

            entry = new(userId, id, direction, name, offset, total, client);
            _entries[entry.Key] = entry;
            _waiting.AddLast(entry);
            Schedule();
        }

        try
        {
            await entry.Ready.Task.WaitAsync(entry.Stop.Token);
            entry.Stop.Token.ThrowIfCancellationRequested();
            return new Lease(this, entry);
        }
        catch (OperationCanceledException)
        {
            Release(entry, false);
            if (client.IsCancellationRequested) throw;
            throw new ApiError(409, "Queued transfer was stopped.");
        }
    }

    private void Schedule()
    {
        while (_active < _slots && _waiting.First is { } next)
        {
            _waiting.RemoveFirst();
            Entry entry = next.Value;
            entry.Running = true;
            _active++;
            if (entry.State == "queued") entry.State = "running";
            entry.Updated = Now();
            entry.Ready.SetResult();
        }
    }

    public bool IsActive(string userId, string id)
    {
        lock (_gate) return _entries.TryGetValue((userId, id), out var entry) && !entry.Released;
    }

    internal void WhenIdle(string userId, string id, Action action)
    {
        lock (_gate)
        {
            if (IsActive(userId, id)) return;
            action();
        }
    }

    public IReadOnlyList<TransferInfo> List(string userId)
    {
        lock (_gate)
            return _entries.Values.Where(x => x.Key.User == userId).Select(Snapshot)
                .OrderByDescending(x => x.Updated).ToArray();
    }

    private TransferInfo Snapshot(Entry entry)
    {
        int position = 0;
        if (!entry.Running && !entry.Released)
            position = _waiting.TakeWhile(x => x != entry).Count() + 1;
        return new(entry.Key.Id, entry.Direction, entry.Name, Interlocked.Read(ref entry.Offset),
            entry.Total, entry.State, position, Interlocked.Read(ref entry.Updated));
    }

    public TransferInfo? Find(string userId, string id)
    {
        lock (_gate) return _entries.TryGetValue((userId, id), out var entry) ? Snapshot(entry) : null;
    }

    // Cancel outside _gate: callbacks may synchronously finish the request and dispose the lease.
    public TransferInfo? Stop(string userId, string id, bool pause)
    {
        Entry entry;
        TransferInfo result;
        lock (_gate)
        {
            if (!_entries.TryGetValue((userId, id), out var found)) return null;
            entry = found;
            if (entry.Released && entry.State == "completed") return Snapshot(entry);
            entry.State = pause ? "paused" : "canceled";
            entry.Updated = Now();
            result = Snapshot(entry);
            if (entry.Released) return result;
        }
        try { entry.Stop.Cancel(); }
        catch (ObjectDisposedException) { /* The request ended after releasing _gate. */ }
        return result;
    }

    public TransferInfo? Resume(string userId, string id)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue((userId, id), out var entry)) return null;
            if (entry.State == "paused")
            {
                if (!entry.Released) throw new ApiError(409, "Wait for the previous request to close.");
                entry.State = "ready";
                entry.Updated = Now();
            }
            return Snapshot(entry);
        }
    }

    private void Release(Entry entry, bool complete)
    {
        lock (_gate)
        {
            if (entry.Released) return;
            entry.Released = true;
            if (entry.Running) _active--;
            else _waiting.Remove(entry);
            if (complete) entry.State = entry.Offset == entry.Total ? "completed" : "partial";
            else if (entry.State is "running" or "queued") entry.State = "interrupted";
            entry.Updated = Now();
            Schedule();

            if (_entries.Count > MaxHistory)
                foreach (var expired in _entries.Values.Where(x => x.Released)
                    .OrderBy(x => x.Updated).Take(_entries.Count - MaxHistory).ToArray())
                    _entries.Remove(expired.Key);
        }
        entry.Stop.Dispose();
    }

    public sealed class Lease : IDisposable
    {
        private readonly TransferQueue _queue;
        private readonly Entry _entry;
        private bool _completed;

        internal Lease(TransferQueue queue, Entry entry) => (_queue, _entry) = (queue, entry);
        public CancellationToken Token => _entry.Stop.Token;

        public void Report(long offset)
        {
            Interlocked.Exchange(ref _entry.Offset, offset);
            Interlocked.Exchange(ref _entry.Updated, Now());
        }

        public void Complete() => _completed = true;
        public void Dispose() => _queue.Release(_entry, _completed);
    }
}
