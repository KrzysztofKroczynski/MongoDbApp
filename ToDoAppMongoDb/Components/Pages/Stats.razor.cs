using System.Globalization;
using ToDoAppMongoDb.Domain;
using ToDoAppMongoDb.Services;

namespace ToDoAppMongoDb.Components.Pages;

public partial class Stats
{
    private StatsReport? _report;
    private string? _error;
    private bool _loading;
    private bool _includePrivate;

    private IDisposable? _changeSubscription;
    private DebouncedAction? _liveReload;

    protected override Task OnInitializedAsync()
    {
        // Live: recompute the report shortly after relevant changes (debounced: bursts → one reload).
        _liveReload = new DebouncedAction(
            () => InvokeAsync(async () => { await LoadAndHighlightChangesAsync(); StateHasChanged(); }),
            TimeSpan.FromMilliseconds(300));
        _changeSubscription = ChangeFeed.Subscribe(change =>
        {
            if (change.IsRelevantFor(_includePrivate)) _liveReload.Trigger();
            return Task.CompletedTask;
        });

        return LoadAsync();
    }

    public void Dispose()
    {
        _changeSubscription?.Dispose();
        _liveReload?.Dispose();
        GC.SuppressFinalize(this);
    }

    // ---- highlighting what changed after a live reload ----
    private HashSet<string> _changed = [];

    private bool Changed(string key) => _changed.Contains(key);

    /// <summary>
    /// Link to the task list showing exactly the tasks a number counts. Adds private=true when the dashboard
    /// includes private tasks, so the list shows the same set (and the same count).
    /// </summary>
    private string ListUrl(string query)
    {
        if (_includePrivate) query = query.Length == 0 ? "private=true" : $"{query}&private=true";
        return query.Length == 0 ? "" : $"?{query}";
    }

    /// <summary>"Open" = every status except Done.</summary>
    private static readonly string OpenQuery = string.Join("&",
        Enum.GetValues<TodoStatus>().Where(s => s != TodoStatus.Done).Select(s => $"status={s}"));

    /// <summary>Same range as the dashboard counts: open, due today … today + 6 (the list's "to" is inclusive).</summary>
    private static string DueNext7DaysQuery()
    {
        var today = DateTime.UtcNow.Date;
        return $"{OpenQuery}&from={today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" +
               $"&to={today.AddDays(6).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
    }

    private static string WeekKey(WeeklyCompleted w) => $"week:{w.WeekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    /// <summary>Reload, then mark every value that differs from the previous report (or is new).</summary>
    private async Task LoadAndHighlightChangesAsync()
    {
        var before = _report is null ? null : Snapshot(_report);
        await LoadAsync();
        if (before is null || _report is null) return;

        _changed = Snapshot(_report)
            .Where(kv => !before.TryGetValue(kv.Key, out var old) || !Equals(old, kv.Value))
            .Select(kv => kv.Key)
            .ToHashSet();
    }

    /// <summary>Every displayed value under a stable key. Records compare by value, so a whole row is one entry.</summary>
    private static Dictionary<string, object?> Snapshot(StatsReport r)
    {
        var d = r.Dashboard;
        var values = new Dictionary<string, object?>
        {
            ["total"] = d.Total,
            ["open"] = d.Total - d.ByStatus.GetValueOrDefault(nameof(TodoStatus.Done)),
            ["overdue"] = d.Overdue,
            ["due7"] = d.DueNext7Days,
            ["avg"] = d.AvgPriority
        };
        foreach (var s in Enum.GetValues<TodoStatus>()) values[$"status:{s}"] = d.ByStatus.GetValueOrDefault(s.ToString());
        foreach (var t in Enum.GetValues<TaskType>()) values[$"type:{t.ToDiscriminator()}"] = d.ByType.GetValueOrDefault(t.ToDiscriminator());
        foreach (var p in r.Projects) values[$"project:{p.Project}"] = p;
        foreach (var c in r.PriorityByCategory) values[$"prio:{c.Category}"] = c;
        foreach (var c in r.CategoryUsage) values[$"usage:{c.Category}"] = c;
        foreach (var w in r.CompletedPerWeek) values[WeekKey(w)] = w.Count;
        foreach (var c in r.Checklists) values[$"checklist:{c.Id}"] = c;
        return values;
    }

    private async Task LoadAsync()
    {
        _changed = []; // a plain (re)load — initial, Refresh, private toggle — highlights nothing
        _loading = true;
        try
        {
            _error = null;
            _report = await StatsService.GetReportAsync(_includePrivate);
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Loading stats failed");
            _error = "Could not load statistics. Is MongoDB running? (docker compose up -d)";
        }
        finally
        {
            _loading = false;
        }
    }
}
