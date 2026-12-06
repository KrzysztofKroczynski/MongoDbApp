using MongoDB.Driver;
using Testcontainers.MongoDb;
using ToDoAppMongoDb.Data;
using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Tests;

/// <summary>One throwaway MongoDB container for the whole test run; each test gets its own collection.</summary>
public sealed class MongoFixture : IAsyncLifetime
{
    // Single-node replica set: change streams (TaskChangeFeed) don't work on a standalone server.
    private readonly MongoDbContainer _container = new MongoDbBuilder("mongo:8.0").WithReplicaSet().Build();

    public IMongoDatabase Database { get; private set; } = default!;

    public async Task InitializeAsync()
    {
        MongoMappings.Register();
        await _container.StartAsync();
        Database = new MongoClient(_container.GetConnectionString()).GetDatabase("tests");
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public async Task<IMongoCollection<TaskItem>> NewCollectionAsync()
    {
        var collection = Database.GetCollection<TaskItem>("tasks_" + Guid.NewGuid().ToString("N"));
        await TaskIndexes.EnsureAsync(collection);
        return collection;
    }
}

[CollectionDefinition(Name)]
public sealed class MongoCollection : ICollectionFixture<MongoFixture>
{
    public const string Name = "mongo";
}
