using Microsoft.Extensions.Options;
using MongoDB.Driver;
using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Data;

/// <summary>
/// Database setup done by the APP on every startup.
///
/// The database setup happens in two places:
///
///   1. docker/mongo-init/src/init-cluster.ts   (TypeScript; runs on `docker compose up`, before the app)
///      Cluster-level, needs admin rights: shards, zones, creating the sharded "tasks" collection.
///
///   2. this class                           (runs when the app starts)
///      Everything the app's queries depend on:
///        a) indexes      → <see cref="TaskIndexes"/>
///        b) demo data    → <see cref="SeedData"/> (only if the collection is empty and seeding is enabled)
///
/// Both steps are safe to repeat: existing indexes are left alone, demo data is only inserted into an empty collection.
/// </summary>
public sealed class DatabaseSetup(
    IMongoCollection<TaskItem> tasks,
    IOptions<MongoOptions> options,
    IHostEnvironment env,
    ILogger<DatabaseSetup> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await TaskIndexes.EnsureAsync(tasks, cancellationToken);
            await SeedIfEmptyAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // Don't crash the app; pages show a friendly error while MongoDB is unreachable.
            logger.LogError(ex, "Database setup failed. Is the cluster running? (docker compose up -d)");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task SeedIfEmptyAsync(CancellationToken ct)
    {
        var seedEnabled = options.Value.SeedDemoData ?? env.IsDevelopment();
        if (!seedEnabled) return;
        if (await tasks.EstimatedDocumentCountAsync(cancellationToken: ct) > 0) return;

        var now = DateTime.UtcNow;
        var demo = SeedData.Create(now).Concat(SeedData.CreatePrivate(now)).ToList();

        // One insert; mongos sends each document to the shard its "visibility" belongs to.
        await tasks.InsertManyAsync(demo, cancellationToken: ct);

        logger.LogInformation("Inserted {Count} demo tasks ({Private} private)",
            demo.Count, demo.Count(t => t.Visibility == TaskVisibility.Private));
    }
}
