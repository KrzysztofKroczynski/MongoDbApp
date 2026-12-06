using ToDoAppMongoDb.Data;
using ToDoAppMongoDb.Services;

namespace ToDoAppMongoDb.Tests;

/// <summary>The LINQ statistics must produce exactly the same report as the BsonDocument pipelines.</summary>
[Collection(MongoCollection.Name)]
public sealed class StatsServiceLinqTests(MongoFixture fx)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Linq_version_matches_pipeline_version(bool includePrivate)
    {
        var col = await fx.NewCollectionAsync();
        var now = DateTime.UtcNow;
        await col.InsertManyAsync(SeedData.Create(now).Concat(SeedData.CreatePrivate(now)));

        var expected = await new StatsService(col).GetReportAsync(includePrivate);
        var actual = await new StatsServiceLinq(col).GetReportAsync(includePrivate);

        // dashboard
        Assert.Equal(expected.Dashboard.Total, actual.Dashboard.Total);
        Assert.Equal(Sorted(expected.Dashboard.ByStatus), Sorted(actual.Dashboard.ByStatus));
        Assert.Equal(Sorted(expected.Dashboard.ByType), Sorted(actual.Dashboard.ByType));
        Assert.Equal(expected.Dashboard.Overdue, actual.Dashboard.Overdue);
        Assert.Equal(expected.Dashboard.DueNext7Days, actual.Dashboard.DueNext7Days);
        Assert.Equal(expected.Dashboard.TasksWithPriority, actual.Dashboard.TasksWithPriority);
        Assert.Equal(expected.Dashboard.AvgPriority!.Value, actual.Dashboard.AvgPriority!.Value, 9);

        // lists (records with only scalar members → value equality)
        Assert.Equal(expected.Projects, actual.Projects);
        Assert.Equal(expected.CompletedPerWeek, actual.CompletedPerWeek);
        Assert.Equal(expected.Checklists, actual.Checklists);
        Assert.Equal(Rounded(expected.PriorityByCategory), Rounded(actual.PriorityByCategory));
        // $sortByCount leaves the order of equal counts open → compare as count desc, name asc
        Assert.Equal(expected.CategoryUsage.OrderByDescending(c => c.Count).ThenBy(c => c.Category), actual.CategoryUsage);

        // sanity: the toggle actually changes the data
        Assert.Equal(includePrivate, actual.Projects.Any(p => p.Project == "Escape plan: goat farming"));
    }

    private static List<KeyValuePair<string, int>> Sorted(IReadOnlyDictionary<string, int> d) => d.OrderBy(kv => kv.Key).ToList();

    private static List<CategoryPriority> Rounded(IEnumerable<CategoryPriority> list) =>
        list.Select(c => c with { AvgPriority = Math.Round(c.AvgPriority, 9) }).ToList();
}
