using ToDoAppMongoDb.Data;
using ToDoAppMongoDb.Domain;
using ToDoAppMongoDb.Services;

namespace ToDoAppMongoDb.Tests;

/// <summary>Every dashboard tile links to the task list; the list behind the link must show the same number.</summary>
[Collection(MongoCollection.Name)]
public sealed class DashboardLinksTests(MongoFixture fx)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task List_behind_each_tile_has_the_tile_count(bool includePrivate)
    {
        var col = await fx.NewCollectionAsync();
        var now = DateTime.UtcNow;
        await col.InsertManyAsync(SeedData.Create(now).Concat(SeedData.CreatePrivate(now)));

        var d = (await new StatsService(col).GetReportAsync(includePrivate)).Dashboard;
        var repo = new TaskRepository(col);
        var scope = new TaskQuery { Visibility = includePrivate ? null : TaskVisibility.Public }; // = &private=true or not
        var today = now.Date;
        TodoStatus[] open = [TodoStatus.Todo, TodoStatus.InProgress]; // what the "Open" link puts in the URL

        async Task<long> Count(TaskQuery q) => (await repo.SearchAsync(q)).Total;

        Assert.Equal(d.Total, await Count(scope));                                                    // All tasks
        Assert.Equal(d.Total - d.ByStatus.GetValueOrDefault("Done"), await Count(scope with { Statuses = open }));  // Open
        Assert.Equal(d.Overdue, await Count(scope with { OverdueOnly = true }));                       // Overdue
        Assert.Equal(d.DueNext7Days, await Count(scope with { Statuses = open, DueFrom = today, DueTo = today.AddDays(6) })); // Due in 7 days
        Assert.Equal(d.TasksWithPriority, await Count(scope with { MinPriority = 1 }));                // Average priority
    }
}
