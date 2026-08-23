namespace GameServer;

/// <summary>
/// Serializes work per game id. Every mutating request is load -> mutate -> save,
/// which is a read-modify-write with no protection of its own: two overlapping
/// requests for the same game read the same snapshot and the second save wins,
/// silently dropping the first one's mutation. Holding this for the whole
/// load/save span makes that impossible within one host.
///
/// Across hosts (Functions scale-out) the guard is the Cosmos ETag in
/// <see cref="CosmosGameStore"/>, which surfaces as
/// <see cref="ConcurrencyConflictException"/>. This lock is what keeps that the
/// rare case rather than the normal one.
/// </summary>
public sealed class GameLock
{
    readonly Dictionary<string, Entry> _entries = new();
    readonly Lock _gate = new();

    public async Task<T> Run<T>(string gameId, Func<Task<T>> body)
    {
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(gameId, out entry!))
                _entries[gameId] = entry = new Entry();
            entry.Waiters++;
        }

        await entry.Semaphore.WaitAsync();
        try
        {
            return await body();
        }
        finally
        {
            entry.Semaphore.Release();
            // Drop the entry once nobody is holding or waiting on it, so a
            // long-lived host doesn't accumulate one semaphore per game it has
            // ever served. The gate makes the decrement-and-remove atomic with
            // respect to the increment above, so a new arrival can't adopt an
            // entry that is about to be removed.
            lock (_gate)
            {
                if (--entry.Waiters == 0)
                    _entries.Remove(gameId);
            }
        }
    }

    sealed class Entry
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int Waiters;
    }
}
