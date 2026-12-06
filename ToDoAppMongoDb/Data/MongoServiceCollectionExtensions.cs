using Microsoft.Extensions.Options;
using MongoDB.Driver;
using ToDoAppMongoDb.Domain;
using ToDoAppMongoDb.Services;

namespace ToDoAppMongoDb.Data;

public static class MongoServiceCollectionExtensions
{
    /// <summary>
    /// Wires MongoDB into the app:
    ///   1. BSON mapping rules (camelCase, enums as strings, "type" discriminator, ...)
    ///   2. one client → database → "tasks" collection, from the "Mongo" config section
    ///   3. repository + statistics services
    ///   4. <see cref="DatabaseSetup"/>: creates indexes and demo data when the app starts
    ///   5. <see cref="TaskChangeFeed"/>: change stream → live updates in open pages
    /// </summary>
    public static IServiceCollection AddMongo(this IServiceCollection services, IConfiguration configuration)
    {
        MongoMappings.Register();

        services.Configure<MongoOptions>(configuration.GetSection(MongoOptions.Section));
        static MongoOptions Options(IServiceProvider sp) => sp.GetRequiredService<IOptions<MongoOptions>>().Value;

        // Client, database and collection are thread-safe and meant to be singletons (the client owns the connection pool).
        services.AddSingleton<IMongoClient>(sp => new MongoClient(Options(sp).ConnectionString));
        services.AddSingleton(sp => sp.GetRequiredService<IMongoClient>().GetDatabase(Options(sp).Database));
        services.AddSingleton(sp => sp.GetRequiredService<IMongoDatabase>().GetCollection<TaskItem>(Options(sp).TasksCollection));

        services.AddScoped<ITaskRepository, TaskRepository>();
        services.AddScoped<IStatsService, StatsService>();
        services.AddHostedService<DatabaseSetup>();

        // Change stream: one background watcher for the whole app; pages subscribe to it for live updates.
        services.AddSingleton<TaskChangeFeed>();
        services.AddSingleton<ITaskChangeFeed>(sp => sp.GetRequiredService<TaskChangeFeed>());
        services.AddHostedService(sp => sp.GetRequiredService<TaskChangeFeed>());

        return services;
    }
}
