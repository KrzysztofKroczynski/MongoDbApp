using System.Collections.Immutable;
using MongoDB.Bson;
using MongoDB.Driver;
using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Services;

public enum TaskChangeKind
{
    Inserted,
    Updated,
    Replaced,
    Deleted
}

/// <summary>
/// One change to the tasks collection, reduced to what pages need to decide whether to refresh.
/// Task contents are deliberately not included — pages re-run their own (visibility-scoped) query.
/// </summary>
/// <param name="Visibility">
/// Taken from the change's documentKey, which on a sharded collection always contains the shard key
/// ({ visibility, _id }). Null when unknown (e.g. an update on an unsharded collection) — treat as "may be relevant".
/// </param>
public sealed record TaskChanged(TaskChangeKind Kind, string Id, TaskVisibility? Visibility)
{
    /// <summary>Whether a view that does / doesn't include private tasks should react to this change.</summary>
    public bool IsRelevantFor(bool includePrivate) => includePrivate || Visibility != TaskVisibility.Private;
}

public interface ITaskChangeFeed
{
    /// <summary>True while the change stream is open.</summary>
    bool IsLive { get; }

    /// <summary>Raised when <see cref="IsLive"/> changes.</summary>
    event Action<bool>? LiveChanged;

    /// <summary>Handlers are called on a background thread; Blazor components must use InvokeAsync.</summary>
    IDisposable Subscribe(Func<TaskChanged, Task> handler);
}

/// <summary>
/// Watches the tasks collection with a MongoDB change stream and forwards every change to the subscribed pages.
///
/// * One stream per app (not per browser tab). Opened through mongos, it covers both shards; MongoDB merges the
///   shards' changes into one stream in cluster-time order.
/// * Moving a task between shards (visibility change) arrives as a delete on the old shard + an insert on the new one.
/// * After each batch the resume token is kept; after a connection error the stream continues from that token,
///   so no change is lost. If the token can no longer be used, it starts fresh.
/// </summary>
public sealed class TaskChangeFeed(IMongoCollection<TaskItem> tasks, ILogger<TaskChangeFeed> logger)
    : BackgroundService, ITaskChangeFeed
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    // Only document changes; ignores drop/rename/invalidate etc.
    private static readonly PipelineDefinition<ChangeStreamDocument<TaskItem>, ChangeStreamDocument<TaskItem>> OnlyDocumentChanges =
        new EmptyPipelineDefinition<ChangeStreamDocument<TaskItem>>()
            .Match(c => c.OperationType == ChangeStreamOperationType.Insert
                        || c.OperationType == ChangeStreamOperationType.Update
                        || c.OperationType == ChangeStreamOperationType.Replace
                        || c.OperationType == ChangeStreamOperationType.Delete);

    private ImmutableArray<Func<TaskChanged, Task>> _handlers = [];
    private bool _isLive;

    public bool IsLive => _isLive;
    public event Action<bool>? LiveChanged;

    public IDisposable Subscribe(Func<TaskChanged, Task> handler)
    {
        ImmutableInterlocked.Update(ref _handlers, h => h.Add(handler));
        return new Subscription(() => ImmutableInterlocked.Update(ref _handlers, h => h.Remove(handler)));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        BsonDocument? resumeToken = null;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var options = new ChangeStreamOptions { ResumeAfter = resumeToken };
                using var cursor = await tasks.WatchAsync(OnlyDocumentChanges, options, stoppingToken);
                SetLive(true);

                while (await cursor.MoveNextAsync(stoppingToken))
                {
                    foreach (var change in cursor.Current)
                        await PublishAsync(ToTaskChanged(change));

                    resumeToken = cursor.GetResumeToken();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SetLive(false);
                if (ex is MongoCommandException && resumeToken is not null)
                {
                    // e.g. the token fell out of the oplog: continue from "now" instead of failing forever.
                    resumeToken = null;
                }

                logger.LogWarning(ex, "Change stream interrupted, retrying in {Delay}s", RetryDelay.TotalSeconds);
                try
                {
                    await Task.Delay(RetryDelay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        SetLive(false);
    }

    private static TaskChanged ToTaskChanged(ChangeStreamDocument<TaskItem> change)
    {
        var key = change.DocumentKey;
        var id = key[Fields.Id].ToString()!;

        TaskVisibility? visibility =
            key.TryGetValue(Fields.Visibility, out var v) && Enum.TryParse<TaskVisibility>(v.AsString, out var parsed)
                ? parsed
                : change.FullDocument?.Visibility; // unsharded collection: only inserts/replaces carry it

        var kind = change.OperationType switch
        {
            ChangeStreamOperationType.Insert => TaskChangeKind.Inserted,
            ChangeStreamOperationType.Replace => TaskChangeKind.Replaced,
            ChangeStreamOperationType.Delete => TaskChangeKind.Deleted,
            _ => TaskChangeKind.Updated
        };

        return new TaskChanged(kind, id, visibility);
    }

    private async Task PublishAsync(TaskChanged change)
    {
        logger.LogDebug("Task change: {Kind} {Id} ({Visibility})", change.Kind, change.Id, change.Visibility);
        foreach (var handler in _handlers)
        {
            try
            {
                await handler(change);
            }
            catch (Exception ex)
            {
                // One broken subscriber (e.g. a disconnected page) must not stop the feed.
                logger.LogWarning(ex, "Change subscriber failed");
            }
        }
    }

    private void SetLive(bool live)
    {
        if (_isLive == live) return;
        _isLive = live;
        LiveChanged?.Invoke(live);
    }

    private sealed class Subscription(Action unsubscribe) : IDisposable
    {
        private Action? _unsubscribe = unsubscribe;
        public void Dispose() => Interlocked.Exchange(ref _unsubscribe, null)?.Invoke();
    }
}

/// <summary>
/// Collapses bursts of change events into one reload (e.g. the 32 inserts of the demo data):
/// every <see cref="Trigger"/> restarts the timer; the reload runs once the events stop for <c>delay</c>.
/// </summary>
public sealed class DebouncedAction(Func<Task> action, TimeSpan delay) : IDisposable
{
    private CancellationTokenSource? _pending;

    public void Trigger()
    {
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _pending, cts)?.Cancel();
        _ = RunAsync(cts.Token);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
            await action();
        }
        catch (OperationCanceledException)
        {
            // superseded by a newer trigger
        }
    }

    public void Dispose() => Interlocked.Exchange(ref _pending, null)?.Cancel();
}
