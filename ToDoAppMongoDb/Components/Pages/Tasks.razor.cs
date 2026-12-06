using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using ToDoAppMongoDb.Components.Shared;
using ToDoAppMongoDb.Domain;
using ToDoAppMongoDb.Services;

namespace ToDoAppMongoDb.Components.Pages;

public partial class Tasks
{
    // Filter state is mirrored in the query string → filtered views are bookmarkable and survive refresh.
    [SupplyParameterFromQuery(Name = "q")] 
    public string? QText { get; set; }

    [SupplyParameterFromQuery(Name = "type")]
    public string? QType { get; set; }

    [SupplyParameterFromQuery(Name = "status")]
    public string[]? QStatuses { get; set; }

    [SupplyParameterFromQuery(Name = "cat")]
    public string[]? QCategories { get; set; }

    [SupplyParameterFromQuery(Name = "all")]
    public bool QMatchAll { get; set; }

    [SupplyParameterFromQuery(Name = "pmin")]
    public int? QMinPriority { get; set; }

    [SupplyParameterFromQuery(Name = "pmax")]
    public int? QMaxPriority { get; set; }

    [SupplyParameterFromQuery(Name = "from")]
    public string? QDueFrom { get; set; }

    [SupplyParameterFromQuery(Name = "to")]
    public string? QDueTo { get; set; }

    [SupplyParameterFromQuery(Name = "overdue")]
    public bool QOverdue { get; set; }

    [SupplyParameterFromQuery(Name = "private")]
    public bool QIncludePrivate { get; set; }

    [SupplyParameterFromQuery(Name = "project")]
    public string? QProject { get; set; }

    [SupplyParameterFromQuery(Name = "ck")]
    public string? QCustomKey { get; set; }

    [SupplyParameterFromQuery(Name = "cv")]
    public string? QCustomValue { get; set; }

    [SupplyParameterFromQuery(Name = "sort")]
    public string? QSort { get; set; }

    [SupplyParameterFromQuery(Name = "page")]
    public int? QPage { get; set; }

    private const string DateFormat = "yyyy-MM-dd";
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");
    private FilterState _f = new();
    private bool _showMore;
    private PagedResult<TaskItem>? _result;
    private IReadOnlyList<string> _categories = [];
    private IReadOnlyList<string> _projects = [];
    private string? _error;
    private TaskItem? _toDelete;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _debounceCts;

    private bool? _lookupsIncludePrivate;

    /// <summary>Category/project chips come from the same scope as the list (public only, or both shards).</summary>
    private async Task LoadLookupsAsync()
    {
        try
        {
            var visibility = _f.IncludePrivate ? (TaskVisibility?)null : TaskVisibility.Public;
            _categories = await Repo.GetCategoriesAsync(visibility);
            _projects = await Repo.GetProjectsAsync(visibility);
            _lookupsIncludePrivate = _f.IncludePrivate;
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Loading lookups failed");
        }
    }

    // ---- live updates (change stream) ----
    private IDisposable? _changeSubscription;
    private DebouncedAction? _liveReload;
    private readonly ConcurrentDictionary<string, byte> _changedIds = new(); // collected between reloads
    private HashSet<string> _highlighted = [];                               // rows flashed after a live reload

    protected override void OnInitialized()
    {
        _liveReload = new DebouncedAction(() => InvokeAsync(ReloadAfterChangesAsync), TimeSpan.FromMilliseconds(300));
        _changeSubscription = ChangeFeed.Subscribe(OnTaskChanged);
    }

    /// <summary>Called on the change-feed thread: only note the change and (re)start the debounce timer.</summary>
    private Task OnTaskChanged(TaskChanged change)
    {
        if (!change.IsRelevantFor(_f.IncludePrivate)) return Task.CompletedTask;
        if (change.Kind != TaskChangeKind.Deleted) _changedIds[change.Id] = 0;
        _liveReload?.Trigger();
        return Task.CompletedTask;
    }

    private async Task ReloadAfterChangesAsync()
    {
        _highlighted = _changedIds.Keys.ToHashSet();
        _changedIds.Clear();
        await LoadLookupsAsync(); // a change can add or remove a category / project
        await LoadAsync();
        StateHasChanged();
    }

    protected override async Task OnParametersSetAsync()
    {
        _f = FilterState.FromQuery(this);
        if (_f.AdvancedCount > 0) _showMore = true;
        if (_lookupsIncludePrivate != _f.IncludePrivate) await LoadLookupsAsync();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        try
        {
            _error = null;
            _result = await Repo.SearchAsync(_f.ToQuery(), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // superseded by a newer search
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Task search failed");
            _error = "Could not load tasks. Is MongoDB running? (docker compose up -d)";
        }
    }

    private async Task OnTextChanged()
    {
        // Debounce typing: only search 300 ms after the last keystroke.
        _debounceCts?.Cancel();
        _debounceCts = new CancellationTokenSource();
        var token = _debounceCts.Token;
        try
        {
            await Task.Delay(300, token);
            Apply();
        }
        catch (TaskCanceledException)
        {
        }
    }

    private void Apply() => Navigate(page: null);

    private void GoToPage(int page)
    {
        if (_result is null || page < 1 || page > _result.TotalPages) return;
        Navigate(page);
    }

    private void Navigate(int? page)
    {
        var uri = Nav.GetUriWithQueryParameters(_f.ToQueryParameters(page));
        Nav.NavigateTo(uri, replace: true); // triggers OnParametersSetAsync → LoadAsync
    }

    private void Clear()
    {
        _f = new FilterState { IncludePrivate = _f.IncludePrivate }; // view mode survives "clear filters"
        _showMore = false;
        Apply();
    }

    /// <summary>"All" tab.</summary>
    private void ClearStatuses()
    {
        _f.Statuses.Clear();
        Apply();
    }

    /// <summary>Status tabs are toggles: several can be on (e.g. To do + In progress = open tasks).</summary>
    private void ToggleStatus(TodoStatus status)
    {
        if (!_f.Statuses.Remove(status)) _f.Statuses.Add(status);
        Apply();
    }

    private void ToggleCategory(string c)
    {
        if (!_f.Categories.Remove(c)) _f.Categories.Add(c);
        Apply();
    }

    private void SetMatchAll(bool all)
    {
        _f.MatchAll = all;
        Apply();
    }

    private async Task CycleStatus(TaskItem t)
    {
        try
        {
            await Repo.SetStatusAsync(t.Id!, t.Status.Next(), t.Visibility); // targeted to the task's shard
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Status change failed");
            _error = "Could not change status.";
        }
    }

    private async Task OnDeleteClosed(bool confirmed)
    {
        var task = _toDelete;
        _toDelete = null;
        if (!confirmed || task?.Id is null) return;

        try
        {
            await Repo.DeleteAsync(task.Id, task.Visibility);
            await LoadLookupsAsync();
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Delete failed");
            _error = "Could not delete task.";
        }
    }

    public void Dispose()
    {
        _changeSubscription?.Dispose();
        _liveReload?.Dispose();
        _loadCts?.Cancel();
        _debounceCts?.Cancel();
        GC.SuppressFinalize(this);
    }

    private static string StatusIcon(TodoStatus s) => s switch
    {
        TodoStatus.Done => "bi-check-circle-fill",
        TodoStatus.InProgress => "bi-circle-half",
        _ => "bi-circle"
    };

    private static string TypeIcon(TaskType t) => t switch
    {
        TaskType.Deadline => "bi-alarm",
        TaskType.Project => "bi-kanban",
        TaskType.Checklist => "bi-ui-checks",
        _ => "bi-card-text"
    };

    /// <summary>Human-friendly due label ("Due tomorrow", "3 days overdue") + CSS tone.</summary>
    private static (string Text, string Css)? DueInfo(TaskItem t)
    {
        if (t.DueDateValue is not { } dueDate) return null;
        var date = dueDate.Date;
        if (t.Status == TodoStatus.Done) return (date.ToString("d MMM", En), "");

        var days = (date - DateTime.UtcNow.Date).Days;
        return days switch
        {
            < -1 => ($"{-days} days overdue", "due-overdue"),
            -1 => ("1 day overdue", "due-overdue"),
            0 => ("Due today", "due-soon"),
            1 => ("Due tomorrow", "due-soon"),
            <= 7 => ($"Due in {days} days", "due-soon"),
            _ => ($"Due {date.ToString("d MMM", En)}", "")
        };
    }

    /// <summary>Mutable UI-side filter state; converts from query string and to <see cref="TaskQuery"/>.</summary>
    private sealed class FilterState
    {
        public string? Text { get; set; }
        public TaskType? Type { get; set; }
        public List<TodoStatus> Statuses { get; set; } = [];

        public List<string> Categories { get; set; } = [];
        public bool MatchAll { get; set; }
        public int? MinPriority { get; set; }
        public int? MaxPriority { get; set; }
        public DateTime? DueFrom { get; set; }
        public DateTime? DueTo { get; set; }
        public bool Overdue { get; set; }

        /// <summary>View mode, not a filter: off = public shard only (targeted), on = both shards.</summary>
        public bool IncludePrivate { get; set; }

        public string? Project { get; set; }
        public string? CustomKey { get; set; }
        public string? CustomValue { get; set; }
        public TaskSort Sort { get; set; } = TaskSort.DueDateAsc;
        public int Page { get; set; } = 1;

        /// <summary>Number of active filters hidden in the "Filters" panel (shown as a badge).</summary>
        public int AdvancedCount =>
            (MinPriority is not null || MaxPriority is not null ? 1 : 0) +
            (DueFrom is not null || DueTo is not null ? 1 : 0) +
            (Overdue ? 1 : 0) +
            (!string.IsNullOrEmpty(Project) ? 1 : 0) +
            (!string.IsNullOrWhiteSpace(CustomKey) ? 1 : 0);

        public bool HasAny => AdvancedCount > 0 || !string.IsNullOrEmpty(Text) || Type is not null ||
                              Statuses.Count > 0 || Categories.Count > 0;

        public static FilterState FromQuery(Tasks p) => new()
        {
            Text = p.QText,
            Type = Enum.TryParse<TaskType>(p.QType, true, out var type) ? type : null,
            Statuses = (p.QStatuses ?? [])
                .Select(s => Enum.TryParse<TodoStatus>(s, true, out var status) ? status : (TodoStatus?)null)
                .OfType<TodoStatus>()
                .Distinct()
                .ToList(),
            Categories = p.QCategories?.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList() ?? [],
            MatchAll = p.QMatchAll,
            MinPriority = p.QMinPriority,
            MaxPriority = p.QMaxPriority,
            DueFrom = ParseDate(p.QDueFrom),
            DueTo = ParseDate(p.QDueTo),
            Overdue = p.QOverdue,
            IncludePrivate = p.QIncludePrivate,
            Project = p.QProject,
            CustomKey = p.QCustomKey,
            CustomValue = p.QCustomValue,
            Sort = Enum.TryParse<TaskSort>(p.QSort, true, out var sort) ? sort : TaskSort.DueDateAsc,
            Page = Math.Max(1, p.QPage ?? 1)
        };

        public TaskQuery ToQuery() => new()
        {
            Text = Text,
            Type = Type,
            Statuses = Statuses,
            Categories = Categories,
            MatchAllCategories = MatchAll,
            MinPriority = MinPriority,
            MaxPriority = MaxPriority,
            DueFrom = DueFrom,
            DueTo = DueTo,
            OverdueOnly = Overdue,
            Visibility = IncludePrivate ? null : TaskVisibility.Public,
            Project = Project,
            CustomKey = CustomKey,
            CustomValue = CustomValue,
            Sort = Sort,
            Page = Page
        };

        public Dictionary<string, object?> ToQueryParameters(int? page) => new()
        {
            ["q"] = string.IsNullOrWhiteSpace(Text) ? null : Text,
            ["type"] = Type?.ToString(),
            ["status"] = Statuses.Count > 0 ? Statuses.Select(s => s.ToString()).ToArray() : null,
            ["cat"] = Categories.Count > 0 ? Categories.ToArray() : null,
            ["all"] = MatchAll && Categories.Count > 1 ? true : null,
            ["pmin"] = MinPriority,
            ["pmax"] = MaxPriority,
            ["from"] = DueFrom?.ToString(DateFormat, CultureInfo.InvariantCulture),
            ["to"] = DueTo?.ToString(DateFormat, CultureInfo.InvariantCulture),
            ["overdue"] = Overdue ? true : null,
            ["private"] = IncludePrivate ? true : null,
            ["project"] = string.IsNullOrEmpty(Project) ? null : Project,
            ["ck"] = string.IsNullOrWhiteSpace(CustomKey) ? null : CustomKey,
            ["cv"] = string.IsNullOrWhiteSpace(CustomValue) ? null : CustomValue,
            ["sort"] = Sort == TaskSort.DueDateAsc ? null : Sort.ToString(),
            ["page"] = page is > 1 ? page : null
        };

        private static DateTime? ParseDate(string? s) =>
            DateTime.TryParseExact(s, DateFormat, null, DateTimeStyles.None, out var d) ? d : null;
    }
}