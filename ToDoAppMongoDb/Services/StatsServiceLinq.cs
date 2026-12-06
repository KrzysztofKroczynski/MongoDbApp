using MongoDB.Driver;
using MongoDB.Driver.Linq;
using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Services;

/// <summary>
/// Same statistics as <see cref="StatsService"/>, written in LINQ instead of BsonDocument pipelines.
/// The driver translates each query into an aggregation pipeline on the server ($match, $group, $sort, ...),
/// using the class map — so field names, enum values and the "type" discriminator come from the C# model.
///
/// Differences to the BsonDocument version:
///  * LINQ has no $facet → the dashboard counters are several small queries (run in parallel).
///  * Priority / DueDate only exist on DeadlineTask and ProjectTask, so values across both types are queried per
///    type (OfType&lt;T&gt;) and combined in C#.
/// </summary>
public sealed class StatsServiceLinq(IMongoCollection<TaskItem> tasks) : IStatsService
{
    private const int Weeks = 8;

    public async Task<StatsReport> GetReportAsync(bool includePrivate = false, CancellationToken ct = default)
    {
        // Visibility filter first → becomes the first $match → mongos routes on the shard key.
        var source = includePrivate
            ? tasks.AsQueryable()
            : tasks.AsQueryable().Where(t => t.Visibility == TaskVisibility.Public);

        var now = DateTime.UtcNow;
        var dashboard = DashboardAsync(source, now, ct);
        var projects = ProjectsAsync(source, ct);
        var priority = PriorityByCategoryAsync(source, ct);
        var usage = CategoryUsageAsync(source, ct);
        var weekly = CompletedPerWeekAsync(source, now, ct);
        var checklists = ChecklistsAsync(source, ct);

        await Task.WhenAll(dashboard, projects, priority, usage, weekly, checklists);

        return new StatsReport(dashboard.Result, projects.Result, priority.Result, usage.Result, weekly.Result,
            checklists.Result);
    }

    /// <summary>Headline counters. One query per number (no $facet in LINQ), all started in parallel.</summary>
    private static async Task<DashboardStats> DashboardAsync(IQueryable<TaskItem> source, DateTime now, CancellationToken ct)
    {
        var today = now.Date;
        var nextWeek = today.AddDays(7);
        var deadlines = source.OfType<DeadlineTask>();
        var projects = source.OfType<ProjectTask>();

        var total = source.CountAsync(ct);

        var byStatus = source
            .GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var simple = source.OfType<SimpleTask>().CountAsync(ct);
        var deadline = deadlines.CountAsync(ct);
        var project = projects.CountAsync(ct);
        var checklist = source.OfType<ChecklistTask>().CountAsync(ct);

        var overdueDeadlines = deadlines.CountAsync(t => t.Status != TodoStatus.Done && t.DueDate < today, ct);
        var overdueProjects = projects.CountAsync(t => t.Status != TodoStatus.Done && t.DueDate < today, ct);

        var soonDeadlines = deadlines.CountAsync(t => t.Status != TodoStatus.Done && t.DueDate >= today && t.DueDate < nextWeek, ct);
        var soonProjects = projects.CountAsync(t => t.Status != TodoStatus.Done && t.DueDate >= today && t.DueDate < nextWeek, ct);

        var deadlinePrioritySum = deadlines.SumAsync(t => t.Priority, ct);
        var projectPrioritySum = projects.SumAsync(t => t.Priority, ct);

        await Task.WhenAll(total, byStatus, simple, deadline, project, checklist,
            overdueDeadlines, overdueProjects, soonDeadlines, soonProjects, deadlinePrioritySum, projectPrioritySum);

        var withPriority = deadline.Result + project.Result;
        var prioritySum = deadlinePrioritySum.Result + projectPrioritySum.Result;

        return new DashboardStats(
            Total: total.Result,
            ByStatus: byStatus.Result.ToDictionary(x => x.Status.ToString(), x => x.Count),
            ByType: new Dictionary<string, int>
            {
                [TaskTypeNames.Simple] = simple.Result,
                [TaskTypeNames.Deadline] = deadline.Result,
                [TaskTypeNames.Project] = project.Result,
                [TaskTypeNames.Checklist] = checklist.Result
            }.Where(kv => kv.Value > 0).ToDictionary(),
            Overdue: overdueDeadlines.Result + overdueProjects.Result,
            DueNext7Days: soonDeadlines.Result + soonProjects.Result,
            AvgPriority: withPriority == 0 ? null : (double)prioritySum / withPriority,
            TasksWithPriority: withPriority);
    }

    /// <summary>Number of tasks per project, done count, average priority, sum of estimated hours.</summary>
    private static async Task<IReadOnlyList<ProjectStats>> ProjectsAsync(IQueryable<TaskItem> source, CancellationToken ct)
    {
        var rows = await source
            .OfType<ProjectTask>()
            .GroupBy(p => p.Project)
            .Select(g => new
            {
                Project = g.Key,
                Total = g.Count(),
                Done = g.Count(p => p.Status == TodoStatus.Done),
                AvgPriority = g.Average(p => p.Priority),
                Hours = g.Sum(p => p.EstimatedHours ?? 0)
            })
            .OrderByDescending(r => r.Total)
            .ThenBy(r => r.Project)
            .ToListAsync(ct);

        return rows.Select(r => new ProjectStats(r.Project, r.Total, r.Done, r.AvgPriority, r.Hours)).ToList();
    }

    /// <summary>Average priority per category. A task in two categories counts in both (SelectMany = $unwind).</summary>
    private static async Task<IReadOnlyList<CategoryPriority>> PriorityByCategoryAsync(IQueryable<TaskItem> source, CancellationToken ct)
    {
        // Priority exists on two types → sum + count per category for each type, then merge.
        var fromDeadlines = source
            .OfType<DeadlineTask>()
            .SelectMany(t => t.Categories, (t, category) => new { Category = category, t.Priority })
            .GroupBy(x => x.Category)
            .Select(g => new { Category = g.Key, Sum = g.Sum(x => x.Priority), Count = g.Count() })
            .ToListAsync(ct);

        var fromProjects = source
            .OfType<ProjectTask>()
            .SelectMany(t => t.Categories, (t, category) => new { Category = category, t.Priority })
            .GroupBy(x => x.Category)
            .Select(g => new { Category = g.Key, Sum = g.Sum(x => x.Priority), Count = g.Count() })
            .ToListAsync(ct);

        await Task.WhenAll(fromDeadlines, fromProjects);

        return fromDeadlines.Result.Concat(fromProjects.Result)
            .GroupBy(x => x.Category)
            .Select(g => new CategoryPriority(g.Key, (double)g.Sum(x => x.Sum) / g.Sum(x => x.Count), g.Sum(x => x.Count)))
            .OrderByDescending(c => c.AvgPriority)
            .ThenBy(c => c.Category)
            .ToList();
    }

    /// <summary>How many tasks use each category.</summary>
    private static async Task<IReadOnlyList<CategoryUsage>> CategoryUsageAsync(IQueryable<TaskItem> source, CancellationToken ct)
    {
        var rows = await source
            .SelectMany(t => t.Categories)
            .GroupBy(category => category)
            .Select(g => new { Category = g.Key, Count = g.Count() })
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Category)
            .ToListAsync(ct);

        return rows.Select(r => new CategoryUsage(r.Category, r.Count)).ToList();
    }

    /// <summary>Completed tasks per week (Monday start) for the last 8 weeks, gaps filled with 0.</summary>
    private static async Task<IReadOnlyList<WeeklyCompleted>> CompletedPerWeekAsync(IQueryable<TaskItem> source, DateTime now, CancellationToken ct)
    {
        var from = StartOfWeek(now).AddDays(-7 * (Weeks - 1));

        var rows = await source
            .Where(t => t.CompletedAt >= from)
            .GroupBy(t => t.CompletedAt!.Value.Truncate(DateTimeUnit.WeekStartingMonday)) // → $dateTrunc
            .Select(g => new { WeekStart = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var counts = rows.ToDictionary(r => DateTime.SpecifyKind(r.WeekStart.Date, DateTimeKind.Utc), r => r.Count);

        return Enumerable.Range(0, Weeks)
            .Select(i => from.AddDays(7 * i))
            .Select(week => new WeeklyCompleted(week, counts.GetValueOrDefault(week)))
            .ToList();
    }

    /// <summary>Progress of checklist tasks, computed on the server from the embedded items array.</summary>
    private static async Task<IReadOnlyList<ChecklistProgress>> ChecklistsAsync(IQueryable<TaskItem> source, CancellationToken ct)
    {
        var rows = await source
            .OfType<ChecklistTask>()
            .OrderBy(c => c.Title)
            .Select(c => new
            {
                c.Id,
                c.Title,
                Total = c.Items.Count,                 // → $size
                Done = c.Items.Count(i => i.Done)      // → $size of $filter
            })
            .ToListAsync(ct);

        return rows.Select(r => new ChecklistProgress(r.Id!, r.Title, r.Total, r.Done)).ToList();
    }

    private static DateTime StartOfWeek(DateTime utc)
    {
        var d = utc.Date;
        var diff = ((int)d.DayOfWeek + 6) % 7; // Monday = 0
        return DateTime.SpecifyKind(d.AddDays(-diff), DateTimeKind.Utc);
    }
}
