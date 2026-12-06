using Microsoft.AspNetCore.Components;
using ToDoAppMongoDb.Components.Models;
using ToDoAppMongoDb.Domain;
using ToDoAppMongoDb.Services;

namespace ToDoAppMongoDb.Components.Pages;

public partial class TaskEdit
{
    [Parameter] public string? Id { get; set; }

    /// <summary>/tasks/new?private=true pre-selects the private switch.</summary>
    [SupplyParameterFromQuery(Name = "private")] public bool QPrivate { get; set; }

    private bool _isNew => string.IsNullOrEmpty(Id);
    private TaskFormModel? _model;
    private IReadOnlyList<string> _categories = [];
    private IReadOnlyList<string> _projects = [];
    private bool _notFound;
    private bool _saving;
    private bool _conflict;
    private string? _error;

    /// <summary>Visibility the task has in the database (shard it lives on) — needed to target the update.</summary>
    private TaskVisibility _originalVisibility;

    // ---- live updates (change stream) ----
    private IDisposable? _changeSubscription;
    private TaskChangeKind? _changedElsewhere; // set when this task changes in another tab/session
    private bool _leaving;                     // our own save → ignore the echo of it

    protected override void OnInitialized() => _changeSubscription = ChangeFeed.Subscribe(OnTaskChanged);

    private Task OnTaskChanged(TaskChanged change)
    {
        if (_isNew || _saving || _leaving || change.Id != Id) return Task.CompletedTask;
        return InvokeAsync(() =>
        {
            _changedElsewhere = change.Kind;
            StateHasChanged();
        });
    }

    public void Dispose()
    {
        _changeSubscription?.Dispose();
        GC.SuppressFinalize(this);
    }

    protected override async Task OnParametersSetAsync()
    {
        try
        {
            _categories = await Repo.GetCategoriesAsync();
            _projects = await Repo.GetProjectsAsync();
            await LoadModelAsync();
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Loading task failed");
            _error = "Could not load data. Is MongoDB running? (docker compose up -d)";
        }
    }

    private async Task LoadModelAsync()
    {
        _notFound = false;
        _conflict = false;

        if (_isNew)
        {
            _model = new TaskFormModel { IsPrivate = QPrivate };
            return;
        }

        var task = await Repo.GetAsync(Id!);
        if (task is null)
        {
            _notFound = true;
            _model = null;
            return;
        }

        _model = TaskFormModel.FromDomain(task);
        _originalVisibility = task.Visibility;
    }

    private async Task SaveAsync()
    {
        if (_model is null) return;
        _saving = true;
        _error = null;
        _conflict = false;

        try
        {
            var task = _model.ToDomain();
            if (_model.IsNew) await Repo.CreateAsync(task);
            else await Repo.UpdateAsync(task, _originalVisibility); // changed visibility ⇒ moves to the other shard
            _leaving = true;
            // Show the list in a mode where the saved task is visible.
            Nav.NavigateTo(task.Visibility == TaskVisibility.Private ? "?private=true" : "");
        }
        catch (ConcurrencyException ex)
        {
            _error = ex.Message;
            _conflict = true;
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Saving task failed");
            _error = "Saving failed. Please try again.";
        }
        finally
        {
            _saving = false;
        }
    }

    private async Task ReloadAsync()
    {
        _error = null;
        _changedElsewhere = null;
        await LoadModelAsync();
    }

    private static string TypeHint(TaskType t) => t switch
    {
        TaskType.Simple => "Just a title, description and categories.",
        TaskType.Deadline => "Has a due date, priority and optional reminder.",
        TaskType.Project => "Belongs to a project; has priority, optional due date and estimate.",
        TaskType.Checklist => "Contains a list of sub-items you can tick off.",
        _ => ""
    };
}
