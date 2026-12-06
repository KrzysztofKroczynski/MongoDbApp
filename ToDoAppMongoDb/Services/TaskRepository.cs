using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Services;

public sealed partial class TaskRepository(IMongoCollection<TaskItem> tasks) : ITaskRepository
{
    private static readonly FilterDefinitionBuilder<TaskItem> F = Builders<TaskItem>.Filter;
    private static readonly UpdateDefinitionBuilder<TaskItem> U = Builders<TaskItem>.Update;
    private static readonly SortDefinitionBuilder<TaskItem> S = Builders<TaskItem>.Sort;

    /// <summary>Allowed custom field names: simple identifiers (keeps names tidy and searchable as whole words).</summary>
    [GeneratedRegex("^[A-Za-z0-9_]{1,50}$")]
    public static partial Regex CustomKeyRegex();

    public async Task<PagedResult<TaskItem>> SearchAsync(TaskQuery query, CancellationToken ct = default)
    {
        var filter = BuildFilter(query);
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 200);

        var findTask = tasks.Find(filter)
            .Sort(BuildSort(query.Sort))
            .Skip((page - 1) * size)
            .Limit(size)
            .ToListAsync(ct);
        var countTask = tasks.CountDocumentsAsync(filter, cancellationToken: ct);

        await Task.WhenAll(findTask, countTask);
        return new PagedResult<TaskItem>(findTask.Result, countTask.Result, page, size);
    }

    public static FilterDefinition<TaskItem> BuildFilter(TaskQuery q)
    {
        var filter = F.Empty;

        // Shard key prefix first: with it mongos targets one shard, without it the query goes to both.
        if (q.Visibility is { } visibility)
            filter &= F.Eq(x => x.Visibility, visibility);

        if (!string.IsNullOrWhiteSpace(q.Text))
            filter &= F.Text(q.Text.Trim());

        if (q.Type is { } type)
            filter &= F.Eq(Fields.Type, type.ToDiscriminator());

        if (q.Statuses is { Count: > 0 } statuses)
            filter &= F.In(x => x.Status, statuses);

        if (q.Categories is { Count: > 0 } cats)
        {
            var normalized = cats.Select(NormalizeCategory).Where(c => c.Length > 0).Distinct().ToList();
            if (normalized.Count > 0)
                filter &= q.MatchAllCategories
                    ? F.All(x => x.Categories, normalized)
                    : F.AnyIn(x => x.Categories, normalized);
        }

        // Tasks without a priority field (simple/checklist) are naturally excluded by range filters.
        if (q.MinPriority is { } min) filter &= F.Gte(Fields.Priority, min);
        if (q.MaxPriority is { } max) filter &= F.Lte(Fields.Priority, max);

        if (q.DueFrom is { } from) filter &= F.Gte(Fields.DueDate, AsUtcDate(from));
        if (q.DueTo is { } to) filter &= F.Lt(Fields.DueDate, AsUtcDate(to).AddDays(1)); // inclusive "to" day

        if (q.OverdueOnly)
            filter &= F.Lt(Fields.DueDate, DateTime.UtcNow.Date) & F.Ne(x => x.Status, TodoStatus.Done);

        if (!string.IsNullOrWhiteSpace(q.Project))
            filter &= F.Eq(Fields.Project, q.Project.Trim());

        if (!string.IsNullOrWhiteSpace(q.CustomKey) && CustomKeyRegex().IsMatch(q.CustomKey.Trim()))
        {
            // Attribute pattern: custom = [ { k, v } ] → match key and value on the SAME array element.
            var match = new BsonDocument("k", q.CustomKey.Trim());
            if (!string.IsNullOrWhiteSpace(q.CustomValue))
                match["v"] = new BsonRegularExpression($"^{Regex.Escape(q.CustomValue.Trim())}$", "i");
            filter &= new BsonDocument(Fields.Custom, new BsonDocument("$elemMatch", match));
        }

        return filter;
    }

    private static SortDefinition<TaskItem> BuildSort(TaskSort sort) => sort switch
    {
        // Documents without dueDate sort first in ascending order (missing < any date) — createdAt breaks ties.
        TaskSort.DueDateAsc => S.Ascending(Fields.DueDate).Descending(Fields.CreatedAt),
        TaskSort.PriorityDesc => S.Descending(Fields.Priority).Ascending(Fields.DueDate),
        TaskSort.CreatedDesc => S.Descending(Fields.CreatedAt),
        TaskSort.TitleAsc => S.Ascending(Fields.Title),
        _ => S.Descending(Fields.CreatedAt)
    };

    public async Task<TaskItem?> GetAsync(string id, CancellationToken ct = default)
    {
        if (!ObjectId.TryParse(id, out _)) return null;
        return await tasks.Find(F.Eq(x => x.Id, id)).FirstOrDefaultAsync(ct);
    }

    public async Task<string> CreateAsync(TaskItem task, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        task.Id = null;
        task.CreatedAt = now;
        task.UpdatedAt = now;
        task.Version = 1;
        Normalize(task, now);

        await tasks.InsertOneAsync(task, cancellationToken: ct);
        return task.Id!;
    }

    public async Task UpdateAsync(TaskItem task, TaskVisibility? originalVisibility = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(task.Id);

        var expectedVersion = task.Version;
        var currentVisibility = originalVisibility ?? task.Visibility;
        var now = DateTime.UtcNow;
        task.UpdatedAt = now;
        task.Version = expectedVersion + 1;
        Normalize(task, now);

        // Replace (not $set): the type may have changed, so the whole document shape changes.
        // The filter carries the FULL current shard key ({visibility, _id}) → targeted to one shard.
        // If task.Visibility differs from currentVisibility this is a shard key value update: allowed as a
        // retryable write (driver default), mongos removes the document from one shard and inserts it into
        // the other in an internal distributed transaction.
        var result = await tasks.ReplaceOneAsync(
            F.Eq(x => x.Visibility, currentVisibility) & F.Eq(x => x.Id, task.Id) & F.Eq(x => x.Version, expectedVersion),
            task,
            cancellationToken: ct);

        if (result.MatchedCount == 0)
        {
            task.Version = expectedVersion;
            var exists = await tasks.Find(F.Eq(x => x.Id, task.Id)).AnyAsync(ct);
            throw new ConcurrencyException(exists
                ? "This task was modified by someone else. Reload it and apply your changes again."
                : "This task no longer exists.");
        }
    }

    public async Task<bool> DeleteAsync(string id, TaskVisibility? visibility = null, CancellationToken ct = default)
    {
        if (!ObjectId.TryParse(id, out _)) return false;
        var result = await tasks.DeleteOneAsync(ById(id, visibility), ct);
        return result.DeletedCount > 0;
    }

    /// <summary>{ visibility, _id } when visibility is known (targeted), otherwise just { _id } (broadcast).</summary>
    private static FilterDefinition<TaskItem> ById(string id, TaskVisibility? visibility) =>
        visibility is { } v ? F.Eq(x => x.Visibility, v) & F.Eq(x => x.Id, id) : F.Eq(x => x.Id, id);

    public Task SetStatusAsync(string id, TodoStatus status, TaskVisibility? visibility = null, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var update = U.Set(x => x.Status, status)
            .Set(x => x.UpdatedAt, now)
            .Inc(x => x.Version, 1);

        update = status == TodoStatus.Done
            ? update.Set(Fields.CompletedAt, now)
            : update.Unset(Fields.CompletedAt);

        return tasks.UpdateOneAsync(ById(id, visibility), update, cancellationToken: ct);
    }

    public Task ToggleChecklistItemAsync(string id, int index, bool done, TaskVisibility? visibility = null, CancellationToken ct = default)
    {
        // Positional update of an embedded array element: items.<index>.done
        var update = U.Set($"{Fields.Items}.{index}.done", done)
            .Set(x => x.UpdatedAt, DateTime.UtcNow)
            .Inc(x => x.Version, 1);

        return tasks.UpdateOneAsync(
            ById(id, visibility) & F.Eq(Fields.Type, TaskTypeNames.Checklist),
            update, cancellationToken: ct);
    }

    public async Task<IReadOnlyList<string>> GetCategoriesAsync(TaskVisibility? visibility = null, CancellationToken ct = default)
    {
        var pipeline = new[]
        {
            VisibilityMatch(visibility),
            new BsonDocument("$unwind", FieldRefs.Categories),
            new BsonDocument("$group", new BsonDocument("_id", FieldRefs.Categories)),
            new BsonDocument("$sort", new BsonDocument("_id", 1))
        };
        var cursor = await tasks.AggregateAsync<BsonDocument>(pipeline, cancellationToken: ct);
        var docs = await cursor.ToListAsync(ct);
        return docs.Select(d => d["_id"].AsString).ToList();
    }

    public async Task<IReadOnlyList<string>> GetProjectsAsync(TaskVisibility? visibility = null, CancellationToken ct = default)
    {
        var pipeline = new[]
        {
            VisibilityMatch(visibility),
            new BsonDocument("$match", new BsonDocument(Fields.Project, new BsonDocument("$exists", true))),
            new BsonDocument("$group", new BsonDocument("_id", FieldRefs.Project)),
            new BsonDocument("$sort", new BsonDocument("_id", 1))
        };
        var cursor = await tasks.AggregateAsync<BsonDocument>(pipeline, cancellationToken: ct);
        var docs = await cursor.ToListAsync(ct);
        return docs.Select(d => d["_id"].AsString).ToList();
    }

    /// <summary>Leading $match on the shard key prefix (empty match = all shards).</summary>
    private static BsonDocument VisibilityMatch(TaskVisibility? visibility) =>
        new("$match", visibility is { } v ? new BsonDocument(Fields.Visibility, v.ToString()) : new BsonDocument());

    public static string NormalizeCategory(string c) => c.Trim().ToLowerInvariant();

    private static DateTime AsUtcDate(DateTime d) => DateTime.SpecifyKind(d.Date, DateTimeKind.Utc);

    private static void Normalize(TaskItem task, DateTime now)
    {
        if (!Enum.IsDefined(task.Visibility)) task.Visibility = TaskVisibility.Public; // shard key must be valid
        task.Title = task.Title.Trim();
        task.Description = string.IsNullOrWhiteSpace(task.Description) ? null : task.Description.Trim();
        task.Categories = task.Categories.Select(NormalizeCategory).Where(c => c.Length > 0).Distinct().ToList();

        if (task.Custom is { Count: 0 }) task.Custom = null;

        if (task.Status == TodoStatus.Done) task.CompletedAt ??= now;
        else task.CompletedAt = null;

        switch (task)
        {
            case DeadlineTask d:
                d.DueDate = AsUtcDate(d.DueDate);
                d.Priority = Math.Clamp(d.Priority, 1, 5);
                break;
            case ProjectTask p:
                p.Project = p.Project.Trim();
                p.Priority = Math.Clamp(p.Priority, 1, 5);
                if (p.DueDate is { } due) p.DueDate = AsUtcDate(due);
                break;
            case ChecklistTask c:
                c.Items = c.Items.Where(i => !string.IsNullOrWhiteSpace(i.Text))
                    .Select(i => new ChecklistItem { Text = i.Text.Trim(), Done = i.Done }).ToList();
                break;
        }
    }
}
