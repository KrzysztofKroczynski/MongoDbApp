using MongoDB.Bson;
using MongoDB.Driver;
using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Data;

/// <summary>
/// All indexes of the "tasks" collection, in one list.
///
/// (The shard key index { visibility: 1, _id: 1 } is not here — MongoDB creates it itself when
///  docker/mongo-init/src/init-cluster.ts shards the collection.)
///
/// Why most indexes start with "visibility": it is the first field of the shard key. A query that filters on
/// visibility goes to ONE shard and can use the index there. Queries over all tasks still use these indexes,
/// because visibility has only two values.
/// </summary>
public static class TaskIndexes
{
    public static Task EnsureAsync(IMongoCollection<TaskItem> tasks, CancellationToken ct = default) =>
        // Creating an index that already exists (same name + keys) does nothing, so this is safe on every startup.
        tasks.Indexes.CreateManyAsync(All, ct);

    private static readonly CreateIndexModel<TaskItem>[] All =
    [
        // Default list: open tasks ordered by due date; overdue filter.
        Index("vis_status_dueDate", new() { [Fields.Visibility] = 1, [Fields.Status] = 1, [Fields.DueDate] = 1 }),

        // Filter by category (multikey: categories is an array).
        Index("vis_categories", new() { [Fields.Visibility] = 1, [Fields.Categories] = 1 }),

        // Filter by project / by priority. Partial: only documents that HAVE the field are indexed
        // (simple and checklist tasks have neither).
        Index("vis_project_partial", new() { [Fields.Visibility] = 1, [Fields.Project] = 1 }, onlyIfExists: Fields.Project),
        Index("vis_priority_partial", new() { [Fields.Visibility] = 1, [Fields.Priority] = -1 }, onlyIfExists: Fields.Priority),

        // Filter by task type.
        Index("vis_type", new() { [Fields.Visibility] = 1, [Fields.Type] = 1 }),

        // Custom field filter "name = value": custom is an array of { k, v }.
        Index("vis_custom_kv", new() { [Fields.Visibility] = 1, [Fields.CustomKey] = 1, [Fields.CustomValue] = 1 }),

        // Search box. NOT prefixed with visibility: a text index with a prefix field requires that field in every
        // search, which would make "search all tasks" impossible.
        FullTextIndex()
    ];

    private static CreateIndexModel<TaskItem> Index(string name, BsonDocument keys, string? onlyIfExists = null) =>
        new(keys, new CreateIndexOptions<TaskItem>
        {
            Name = name,
            PartialFilterExpression = onlyIfExists is null ? null : Builders<TaskItem>.Filter.Exists(onlyIfExists)
        });

    private static CreateIndexModel<TaskItem> FullTextIndex() =>
        new(
            new BsonDocument
            {
                [Fields.Title] = "text",
                [Fields.Description] = "text",
                [Fields.Categories] = "text",
                [Fields.CustomKey] = "text",   // custom field names
                [Fields.CustomValue] = "text"  // custom field values
            },
            new CreateIndexOptions
            {
                Name = "text_search",
                DefaultLanguage = "none", // no English stemming / stop words (content is Polish or mixed)
                Weights = new BsonDocument // a match in the title ranks higher than one in the description
                {
                    [Fields.Title] = 10,
                    [Fields.Categories] = 5,
                    [Fields.CustomKey] = 3,
                    [Fields.CustomValue] = 3,
                    [Fields.Description] = 1
                }
            });
}
