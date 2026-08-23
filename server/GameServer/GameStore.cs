using System.Text.Json;
using Dreamlands.Game;

namespace GameServer;

public interface IGameStore
{
    Task<PlayerState?> Load(string gameId);
    Task Save(PlayerState state);
}

/// <summary>
/// The save lost a race: the document changed between our Load and our Save.
/// Only <see cref="CosmosGameStore"/> can raise it (LocalFileStore is
/// single-host by definition, and <see cref="GameLock"/> covers that case).
/// Callers re-run the action against fresh state rather than retrying the save,
/// since the mutation was computed from a snapshot that is now stale.
/// </summary>
public class ConcurrencyConflictException(string gameId)
    : Exception($"Concurrent write to game '{gameId}'")
{
    public string GameId { get; } = gameId;
}

public class LocalFileStore : IGameStore
{
    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    readonly string _dir;

    public LocalFileStore(string directory)
    {
        _dir = directory;
        Directory.CreateDirectory(_dir);
    }

    public async Task<PlayerState?> Load(string gameId)
    {
        var path = Path.Combine(_dir, $"{gameId}.json");
        if (!File.Exists(path)) return null;
        try
        {
            var json = await File.ReadAllTextAsync(path);
            return JsonSerializer.Deserialize<PlayerState>(json, JsonOpts);
        }
        catch (JsonException)
        {
            return null; // Incompatible save — treat as not found
        }
    }

    public async Task Save(PlayerState state)
    {
        var path = Path.Combine(_dir, $"{state.GameId}.json");
        var json = JsonSerializer.Serialize(state, JsonOpts);
        await File.WriteAllTextAsync(path, json);
    }
}
