using MongoDB.Bson;
using MongoDB.Driver;
using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Services;

public sealed record ProjectStats(string Project, int Total, int Done, double? AvgPriority, double Hours)
{
    public int PercentDone => Total == 0 ? 0 : (int)Math.Round(100.0 * Done / Total);
}

public sealed record CategoryPriority(string Category, double AvgPriority, int Count);

public sealed record CategoryUsage(string Category, int Count);

public sealed record WeeklyCompleted(DateTime WeekStart, int Count);

public sealed record ChecklistProgress(string Id, string Title, int Total, int Done)
{
    public int PercentDone => Total == 0 ? 0 : (int)Math.Round(100.0 * Done / Total);
}

public sealed record DashboardStats(
    int Total,
    IReadOnlyDictionary<string, int> ByStatus,
    IReadOnlyDictionary<string, int> ByType,
    int Overdue,
    int DueNext7Days,
    double? AvgPriority,
    int TasksWithPriority);

public sealed record StatsReport(
    DashboardStats Dashboard,
    IReadOnlyList<ProjectStats> Projects,
    IReadOnlyList<CategoryPriority> PriorityByCategory,
    IReadOnlyList<CategoryUsage> CategoryUsage,
    IReadOnlyList<WeeklyCompleted> CompletedPerWeek,
    IReadOnlyList<ChecklistProgress> Checklists);

public interface IStatsService
{
    /// <param name="includePrivate">
    /// false (default): every pipeline starts with $match { visibility: "Public" } → mongos targets only the
    /// public shard, private data is never read. true: no shard key filter → scatter-gather over both shards.
    /// </param>
    Task<StatsReport> GetReportAsync(bool includePrivate = false, CancellationToken ct = default);
}

/// <summary>
/// Statistics via MongoDB aggregation pipelines. Pipelines are written as BsonDocument stages so they read
/// 1:1 like the mongosh versions in scripts/queries.js.
/// </summary>
public sealed class StatsService(IMongoCollection<TaskItem> tasks) : IStatsService
{
    private const string Done = nameof(TodoStatus.Done);
    private const int Weeks = 8;

    public async Task<StatsReport> GetReportAsync(bool includePrivate = false, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var scope = new Scope(includePrivate);

        var dashboard = DashboardAsync(scope, now, ct);
        var projects = ProjectsAsync(scope, ct);
        var priority = PriorityByCategoryAsync(scope, ct);
        var usage = CategoryUsageAsync(scope, ct);
        var weekly = CompletedPerWeekAsync(scope, now, ct);
        var checklists = ChecklistsAsync(scope, ct);

        await Task.WhenAll(dashboard, projects, priority, usage, weekly, checklists);

        return new StatsReport(dashboard.Result, projects.Result, priority.Result, usage.Result, weekly.Result,
            checklists.Result);
    }

    /// <summary>All headline counters in a single round trip using $facet.</summary>
    private async Task<DashboardStats> DashboardAsync(Scope scope, DateTime now, CancellationToken ct)
    {
        var today = now.Date;
        var notDone = new BsonDocument(Fields.Status, new BsonDocument("$ne", Done));

        var facet = new BsonDocument
        {
            ["total"] = new BsonArray { new BsonDocument("$count", "n") },
            ["byStatus"] = new BsonArray { GroupCount(FieldRefs.Status) },
            ["byType"] = new BsonArray { GroupCount(FieldRefs.Type) },
            ["overdue"] = new BsonArray
            {
                new BsonDocument("$match", new BsonDocument(notDone)
                    .Add(Fields.DueDate, new BsonDocument("$lt", today))),
                new BsonDocument("$count", "n")
            },
            ["dueNext7Days"] = new BsonArray
            {
                new BsonDocument("$match", new BsonDocument(notDone)
                    .Add(Fields.DueDate, new BsonDocument { ["$gte"] = today, ["$lt"] = today.AddDays(7) })),
                new BsonDocument("$count", "n")
            },
            ["avgPriority"] = new BsonArray
            {
                new BsonDocument("$match", new BsonDocument(Fields.Priority, new BsonDocument("$exists", true))),
                new BsonDocument("$group", new BsonDocument
                {
                    ["_id"] = BsonNull.Value,
                    ["avg"] = new BsonDocument("$avg", FieldRefs.Priority),
                    ["n"] = new BsonDocument("$sum", 1)
                })
            }
        };

        var docs = await RunAsync(scope, [new BsonDocument("$facet", facet)], ct);
        var r = docs.Single();

        var avgDoc = r["avgPriority"].AsBsonArray.FirstOrDefault()?.AsBsonDocument;
        return new DashboardStats(
            Total: CountOf(r["total"]),
            ByStatus: ToDictionary(r["byStatus"]),
            ByType: ToDictionary(r["byType"]),
            Overdue: CountOf(r["overdue"]),
            DueNext7Days: CountOf(r["dueNext7Days"]),
            AvgPriority: avgDoc is null ? null : NullableDouble(avgDoc["avg"]),
            TasksWithPriority: avgDoc is null ? 0 : avgDoc["n"].ToInt32());

        static BsonDocument GroupCount(string field) =>
            new("$group", new BsonDocument { ["_id"] = field, ["n"] = new BsonDocument("$sum", 1) });

        static int CountOf(BsonValue arr) =>
            arr.AsBsonArray.FirstOrDefault()?["n"].ToInt32() ?? 0;

        static IReadOnlyDictionary<string, int> ToDictionary(BsonValue arr) =>
            arr.AsBsonArray.Select(x => x.AsBsonDocument)
                .Where(x => x["_id"].IsString)
                .ToDictionary(x => x["_id"].AsString, x => x["n"].ToInt32());
    }

    /// <summary>Number of tasks per project, done count, average priority, sum of estimated hours.</summary>
    private async Task<IReadOnlyList<ProjectStats>> ProjectsAsync(Scope scope, CancellationToken ct)
    {
        BsonDocument[] pipeline =
        [
            new("$match", new BsonDocument(Fields.Type, TaskTypeNames.Project)),
            new("$group", new BsonDocument
            {
                ["_id"] = FieldRefs.Project,
                ["total"] = new BsonDocument("$sum", 1),
                ["done"] = new BsonDocument("$sum", new BsonDocument("$cond", new BsonArray
                {
                    new BsonDocument("$eq", new BsonArray { FieldRefs.Status, Done }), 1, 0
                })),
                ["avgPriority"] = new BsonDocument("$avg", FieldRefs.Priority),
                ["hours"] = new BsonDocument("$sum", FieldRefs.EstimatedHours)
            }),
            new("$sort", new BsonDocument { ["total"] = -1, ["_id"] = 1 })
        ];

        var docs = await RunAsync(scope, pipeline, ct);
        return docs.Select(d => new ProjectStats(
            d["_id"].IsString ? d["_id"].AsString : "(none)",
            d["total"].ToInt32(),
            d["done"].ToInt32(),
            NullableDouble(d["avgPriority"]),
            d["hours"].ToDouble())).ToList();
    }

    /// <summary>Average priority per category. $unwind: a task in 2 categories counts in both.</summary>
    private async Task<IReadOnlyList<CategoryPriority>> PriorityByCategoryAsync(Scope scope, CancellationToken ct)
    {
        BsonDocument[] pipeline =
        [
            new("$match", new BsonDocument(Fields.Priority, new BsonDocument("$exists", true))),
            new("$unwind", FieldRefs.Categories),
            new("$group", new BsonDocument
            {
                ["_id"] = FieldRefs.Categories,
                ["avgPriority"] = new BsonDocument("$avg", FieldRefs.Priority),
                ["count"] = new BsonDocument("$sum", 1)
            }),
            new("$sort", new BsonDocument { ["avgPriority"] = -1, ["_id"] = 1 })
        ];

        var docs = await RunAsync(scope, pipeline, ct);
        return
        [
            .. docs.Select(d =>
                new CategoryPriority(d["_id"].AsString, d["avgPriority"].ToDouble(), d["count"].ToInt32()))
        ];
    }

    /// <summary>How many tasks use each category ($sortByCount = $group + $sort shortcut).</summary>
    private async Task<IReadOnlyList<CategoryUsage>> CategoryUsageAsync(Scope scope, CancellationToken ct)
    {
        BsonDocument[] pipeline =
        [
            new("$unwind", FieldRefs.Categories),
            new("$sortByCount", FieldRefs.Categories)
        ];

        var docs = await RunAsync(scope, pipeline, ct);
        return docs.Select(d => new CategoryUsage(d["_id"].AsString, d["count"].ToInt32())).ToList();
    }

    /// <summary>Completed tasks per ISO week (Monday start) for the last 8 weeks, gaps filled with 0.</summary>
    private async Task<IReadOnlyList<WeeklyCompleted>> CompletedPerWeekAsync(Scope scope, DateTime now, CancellationToken ct)
    {
        var thisMonday = StartOfWeek(now);
        var from = thisMonday.AddDays(-7 * (Weeks - 1));

        BsonDocument[] pipeline =
        [
            new("$match", new BsonDocument(Fields.CompletedAt, new BsonDocument("$gte", from))),
            new("$group", new BsonDocument
            {
                ["_id"] = new BsonDocument("$dateTrunc", new BsonDocument
                {
                    ["date"] = FieldRefs.CompletedAt,
                    ["unit"] = "week",
                    ["startOfWeek"] = "monday"
                }),
                ["n"] = new BsonDocument("$sum", 1)
            }),
            new("$sort", new BsonDocument("_id", 1))
        ];

        var docs = await RunAsync(scope, pipeline, ct);
        var counts = docs.ToDictionary(d => d["_id"].ToUniversalTime().Date, d => d["n"].ToInt32());

        return Enumerable.Range(0, Weeks)
            .Select(i => from.AddDays(7 * i))
            .Select(w => new WeeklyCompleted(w, counts.GetValueOrDefault(w)))
            .ToList();
    }

    /// <summary>Progress of checklist tasks computed from the embedded items array.</summary>
    private async Task<IReadOnlyList<ChecklistProgress>> ChecklistsAsync(Scope scope, CancellationToken ct)
    {
        BsonDocument[] pipeline =
        [
            new("$match", new BsonDocument(Fields.Type, TaskTypeNames.Checklist)),
            new("$project", new BsonDocument
            {
                [Fields.Title] = 1,
                ["total"] = new BsonDocument("$size", new BsonDocument("$ifNull", new BsonArray { FieldRefs.Items, new BsonArray() })),
                ["done"] = new BsonDocument("$size", new BsonDocument("$filter", new BsonDocument
                {
                    ["input"] = new BsonDocument("$ifNull", new BsonArray { FieldRefs.Items, new BsonArray() }),
                    ["cond"] = "$$this.done"
                }))
            }),
            new("$sort", new BsonDocument(Fields.Title, 1))
        ];

        var docs = await RunAsync(scope, pipeline, ct);
        return docs.Select(d => new ChecklistProgress(
            d["_id"].ToString()!, d[Fields.Title].AsString, d["total"].ToInt32(), d["done"].ToInt32())).ToList();
    }

    /// <summary>Which data a report covers; passed explicitly so concurrent reports can't interfere.</summary>
    private readonly record struct Scope(bool IncludePrivate);

    private async Task<List<BsonDocument>> RunAsync(Scope scope, BsonDocument[] pipeline, CancellationToken ct)
    {
        // Scope every pipeline: the visibility $match comes FIRST so mongos can route on the shard key.
        if (!scope.IncludePrivate)
            pipeline = [new("$match", new BsonDocument(Fields.Visibility, nameof(TaskVisibility.Public))), .. pipeline];

        var cursor = await tasks.AggregateAsync<BsonDocument>(pipeline, cancellationToken: ct);
        return await cursor.ToListAsync(ct);
    }

    private static double? NullableDouble(BsonValue v) => v.IsBsonNull ? null : v.ToDouble();

    private static DateTime StartOfWeek(DateTime utc)
    {
        var d = utc.Date;
        var diff = ((int)d.DayOfWeek + 6) % 7; // Monday = 0
        return DateTime.SpecifyKind(d.AddDays(-diff), DateTimeKind.Utc);
    }
}
