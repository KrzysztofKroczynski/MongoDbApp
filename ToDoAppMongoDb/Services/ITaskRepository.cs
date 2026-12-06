using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Services;

public interface ITaskRepository
{
    Task<PagedResult<TaskItem>> SearchAsync(TaskQuery query, CancellationToken ct = default);
    /// <summary>By id only — not targetable (id isn't the shard key prefix), so mongos asks both shards.</summary>
    Task<TaskItem?> GetAsync(string id, CancellationToken ct = default);
    Task<string> CreateAsync(TaskItem task, CancellationToken ct = default);

    /// <summary>
    /// Full replace guarded by Version. Throws <see cref="ConcurrencyException"/> on stale version.
    /// <paramref name="originalVisibility"/> is the visibility the document currently has in the database
    /// (defaults to task.Visibility). If task.Visibility differs, this is a shard key update and MongoDB
    /// moves the document to the other shard.
    /// </summary>
    Task UpdateAsync(TaskItem task, TaskVisibility? originalVisibility = null, CancellationToken ct = default);

    // Optional visibility = shard key prefix → targeted to one shard instead of broadcast.
    Task<bool> DeleteAsync(string id, TaskVisibility? visibility = null, CancellationToken ct = default);
    Task SetStatusAsync(string id, TodoStatus status, TaskVisibility? visibility = null, CancellationToken ct = default);
    Task ToggleChecklistItemAsync(string id, int index, bool done, TaskVisibility? visibility = null, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetCategoriesAsync(TaskVisibility? visibility = null, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetProjectsAsync(TaskVisibility? visibility = null, CancellationToken ct = default);
}
