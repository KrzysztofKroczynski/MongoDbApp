using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using ToDoAppMongoDb.Domain;
using ToDoAppMongoDb.Services;

namespace ToDoAppMongoDb.Tests;

[Collection(MongoCollection.Name)]
public sealed class TaskChangeFeedTests(MongoFixture fx)
{
    [Fact]
    public async Task Feed_reports_inserts_updates_and_deletes()
    {
        var col = await fx.NewCollectionAsync();
        var repo = new TaskRepository(col);
        using var feed = new TaskChangeFeed(col, NullLogger<TaskChangeFeed>.Instance);

        var received = Channel.CreateUnbounded<TaskChanged>();
        using var subscription = feed.Subscribe(c => received.Writer.WriteAsync(c).AsTask());

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await feed.StartAsync(timeout.Token);
        while (!feed.IsLive) await Task.Delay(50, timeout.Token); // stream must be open before we write

        var id = await repo.CreateAsync(new SimpleTask { Title = "secret", Visibility = TaskVisibility.Private });
        await repo.SetStatusAsync(id, TodoStatus.Done, TaskVisibility.Private);
        await repo.DeleteAsync(id, TaskVisibility.Private);

        var inserted = await received.Reader.ReadAsync(timeout.Token);
        var updated = await received.Reader.ReadAsync(timeout.Token);
        var deleted = await received.Reader.ReadAsync(timeout.Token);

        Assert.Equal(new TaskChanged(TaskChangeKind.Inserted, id, TaskVisibility.Private), inserted);
        Assert.Equal(TaskChangeKind.Updated, updated.Kind);
        Assert.Equal(TaskChangeKind.Deleted, deleted.Kind);
        Assert.All([updated, deleted], c => Assert.Equal(id, c.Id));

        // A known-private change is hidden from public-only views; unknown visibility is treated as relevant.
        Assert.False(inserted.IsRelevantFor(includePrivate: false));
        Assert.True(inserted.IsRelevantFor(includePrivate: true));
        Assert.True(new TaskChanged(TaskChangeKind.Updated, id, null).IsRelevantFor(includePrivate: false));

        await feed.StopAsync(CancellationToken.None);
        Assert.False(feed.IsLive);
    }
}
