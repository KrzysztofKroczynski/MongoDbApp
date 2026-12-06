using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Services;

/// <summary>All search/filter/sort/paging criteria for the task list. Null = criterion not applied.</summary>
public sealed record TaskQuery
{
    /// <summary>
    /// Null = all tasks (scatter-gather across both shards). A value adds the shard key prefix to the filter,
    /// so mongos routes the query to that single shard.
    /// </summary>
    public TaskVisibility? Visibility { get; init; }

    public string? Text { get; init; }
    public TaskType? Type { get; init; }
    /// <summary>Any of these statuses (e.g. To do + In progress = "open"). Null/empty = all statuses.</summary>
    public IReadOnlyList<TodoStatus>? Statuses { get; init; }
    public IReadOnlyList<string>? Categories { get; init; }
    public bool MatchAllCategories { get; init; }
    public int? MinPriority { get; init; }
    public int? MaxPriority { get; init; }
    public DateTime? DueFrom { get; init; }
    public DateTime? DueTo { get; init; }
    public bool OverdueOnly { get; init; }
    public string? Project { get; init; }
    public string? CustomKey { get; init; }
    public string? CustomValue { get; init; }

    public TaskSort Sort { get; init; } = TaskSort.DueDateAsc;
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, long Total, int Page, int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 1 : (int)Math.Max(1, Math.Ceiling(Total / (double)PageSize));
}

public sealed class ConcurrencyException(string message) : Exception(message);
