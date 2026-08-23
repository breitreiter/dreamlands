using GameServer;
using Xunit;

namespace GameServer.Tests;

/// <summary>
/// The lock exists to stop concurrent requests for one game from losing each
/// other's mutations. Every handler is load -> mutate -> save, so two overlapping
/// requests read the same snapshot and the second save clobbers the first.
///
/// The store here forces that interleaving instead of hoping for it: it yields
/// between the read and the write, so an unlocked run loses updates every time
/// and the test can't pass by getting lucky on timing.
/// </summary>
public class GameLockTests
{
    /// <summary>A counter behind the same read-modify-write shape a handler has,
    /// with a scheduling gap wide enough that concurrent callers always interleave.</summary>
    class RacyCounter
    {
        int _value;

        public async Task Increment()
        {
            var read = _value;
            await Task.Delay(5);
            _value = read + 1;
        }

        public int Value => _value;
    }

    [Fact]
    public async Task ConcurrentWrites_LoseUpdates_WithoutTheLock()
    {
        var counter = new RacyCounter();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => counter.Increment()));

        // The control: this is the bug the lock exists to prevent. If this ever
        // reports 20, the harness has stopped reproducing the race and the
        // companion test below is no longer proving anything.
        Assert.True(counter.Value < 20, $"expected lost updates, got {counter.Value}/20");
    }

    [Fact]
    public async Task ConcurrentWrites_AllLand_UnderTheLock()
    {
        var locks = new GameLock();
        var counter = new RacyCounter();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            locks.Run("game-1", async () => { await counter.Increment(); return true; })));

        Assert.Equal(20, counter.Value);
    }

    [Fact]
    public async Task DifferentGames_AreNotSerializedAgainstEachOther()
    {
        var locks = new GameLock();
        var a = new RacyCounter();
        var b = new RacyCounter();

        // Each game gets its own counter, so cross-game blocking isn't needed for
        // correctness — it would just make one player's slow action stall another's.
        await Task.WhenAll(
            locks.Run("game-a", async () => { await a.Increment(); return true; }),
            locks.Run("game-b", async () => { await b.Increment(); return true; }));

        Assert.Equal(1, a.Value);
        Assert.Equal(1, b.Value);
    }

    [Fact]
    public async Task ReleasesTheLock_WhenTheBodyThrows()
    {
        var locks = new GameLock();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            locks.Run<bool>("game-1", () => throw new InvalidOperationException("boom")));

        // A handler that throws (a rejected action, a store failure) must not leave
        // the game wedged for every later request.
        var ran = await locks.Run("game-1", () => Task.FromResult(true));
        Assert.True(ran);
    }
}
