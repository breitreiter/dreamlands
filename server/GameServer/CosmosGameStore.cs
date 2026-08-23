using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dreamlands.Game;
using Microsoft.Azure.Cosmos;

namespace GameServer;

public class CosmosGameStore : IGameStore
{
    readonly Container _container;

    public CosmosGameStore(Container container) => _container = container;

    public async Task<PlayerState?> Load(string gameId)
    {
        try
        {
            var response = await _container.ReadItemAsync<GameDocument>(
                gameId, new PartitionKey(gameId));
            response.Resource.State.ConcurrencyToken = response.ETag;
            return response.Resource.State;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (JsonException)
        {
            return null; // Incompatible save — treat as not found
        }
    }

    public async Task Save(PlayerState state)
    {
        var doc = new GameDocument { Id = state.GameId, State = state };
        var options = new ItemRequestOptions();
        if (state.ConcurrencyToken != null)
            options.IfMatchEtag = state.ConcurrencyToken;

        try
        {
            var response = await _container.UpsertItemAsync(doc, new PartitionKey(doc.Id), options);
            state.ConcurrencyToken = response.ETag;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            // Another host wrote this game between our Load and this Save. Translated
            // here so callers never have to know the store is Cosmos; untranslated it
            // escapes as a 500.
            throw new ConcurrencyConflictException(state.GameId);
        }
    }

    public static CosmosClient CreateClient(string connectionString)
    {
        var jsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };
        return new CosmosClient(connectionString, new CosmosClientOptions
        {
            UseSystemTextJsonSerializerWithOptions = jsonOpts,
            // Off by default (verified against SDK 3.46.1: DisableDistributedTracing
            // defaults to true). Every game action does at least one read and one
            // write, so without this the largest slice of request time is invisible.
            CosmosClientTelemetryOptions = new CosmosClientTelemetryOptions
            {
                DisableDistributedTracing = false,
            },
        });
    }

    class GameDocument
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = "";
        public PlayerState State { get; init; } = null!;
    }
}
