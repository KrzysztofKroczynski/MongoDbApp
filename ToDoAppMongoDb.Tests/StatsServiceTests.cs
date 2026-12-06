using ToDoAppMongoDb.Data;
using ToDoAppMongoDb.Domain;
using ToDoAppMongoDb.Services;

namespace ToDoAppMongoDb.Tests;

/// <summary>Runs every aggregation pipeline against the demo seed data and checks exact numbers.</summary>
[Collection(MongoCollection.Name)]
public sealed class StatsServiceTests(MongoFixture fx)
{
    [Fact]
    public async Task Report_on_seed_data_has_expected_numbers()
    {
        var col = await fx.NewCollectionAsync();
        var seed = SeedData.Create(DateTime.UtcNow);
        await col.InsertManyAsync(seed);

        var r = await new StatsService(col).GetReportAsync();

        // $facet dashboard
        Assert.Equal(seed.Count, r.Dashboard.Total);
        Assert.Equal(seed.Count(t => t.Status == TodoStatus.Done), r.Dashboard.ByStatus["Done"]);
        Assert.Equal(seed.Count(t => t.Kind == TaskType.Project), r.Dashboard.ByType["project"]);
        Assert.Equal(seed.Count(t => t.IsOverdue), r.Dashboard.Overdue);
        Assert.Equal(3, r.Dashboard.Overdue);

        var prioritized = seed.Where(t => t.PriorityValue is not null).ToList();
        Assert.Equal(prioritized.Count, r.Dashboard.TasksWithPriority);
        Assert.Equal(prioritized.Average(t => t.PriorityValue!.Value), r.Dashboard.AvgPriority!.Value, 6);

        // tasks per project ($group)
        var app = r.Projects.Single(p => p.Project == "Yet Another To-Do App");
        Assert.Equal(5, app.Total);
        Assert.Equal(2, app.Done);
        Assert.Equal(20, app.Hours);
        Assert.Equal(16 / 5.0, app.AvgPriority!.Value, 6);
        Assert.Equal("Yet Another To-Do App", r.Projects[0].Project); // sorted by total desc

        // avg priority per category ($unwind)
        var finance = r.PriorityByCategory.Single(c => c.Category == "finance");
        Assert.Equal(3, finance.Count);
        Assert.Equal((4 + 5 + 3) / 3.0, finance.AvgPriority, 6);

        // $sortByCount
        Assert.Equal("home", r.CategoryUsage[0].Category);
        Assert.Equal(seed.Count(t => t.Categories.Contains("home")), r.CategoryUsage[0].Count);

        // $dateTrunc weekly — all seed completions are within the last 8 weeks
        Assert.Equal(8, r.CompletedPerWeek.Count);
        Assert.Equal(seed.Count(t => t.CompletedAt is not null), r.CompletedPerWeek.Sum(w => w.Count));

        // checklist progress ($filter + $size)
        var groceries = r.Checklists.Single(c => c.Title == "Groceries for crunch week");
        Assert.Equal(4, groceries.Total);
        Assert.Equal(2, groceries.Done);
        Assert.Equal(50, groceries.PercentDone);
    }

    [Fact]
    public async Task Private_tasks_are_excluded_by_default_and_included_on_request()
    {
        var col = await fx.NewCollectionAsync();
        var now = DateTime.UtcNow;
        var pub = SeedData.Create(now);
        var priv = SeedData.CreatePrivate(now);
        await col.InsertManyAsync(pub.Concat(priv));
        var stats = new StatsService(col);

        var excluded = await stats.GetReportAsync();
        Assert.Equal(pub.Count, excluded.Dashboard.Total);
        Assert.DoesNotContain(excluded.Projects, p => p.Project == "Escape plan: goat farming");
        Assert.DoesNotContain(excluded.CategoryUsage, c => c.Category == "career");
        Assert.DoesNotContain(excluded.Checklists, c => c.Title == "Hide side project from my manager");

        var included = await stats.GetReportAsync(includePrivate: true);
        Assert.Equal(pub.Count + priv.Count, included.Dashboard.Total);
        Assert.Equal(excluded.Dashboard.Overdue + priv.Count(t => t.IsOverdue), included.Dashboard.Overdue);
        var career = included.Projects.Single(p => p.Project == "Escape plan: goat farming");
        Assert.Equal(2, career.Total);
        Assert.Equal(1, career.Done);
        Assert.Contains(included.Checklists, c => c.Title == "Hide side project from my manager");
    }

    [Fact]
    public async Task Report_on_empty_collection_does_not_fail()
    {
        var col = await fx.NewCollectionAsync();
        var r = await new StatsService(col).GetReportAsync();

        Assert.Equal(0, r.Dashboard.Total);
        Assert.Null(r.Dashboard.AvgPriority);
        Assert.Empty(r.Projects);
        Assert.All(r.CompletedPerWeek, w => Assert.Equal(0, w.Count));
    }
}
