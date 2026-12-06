using System.ComponentModel.DataAnnotations;
using ToDoAppMongoDb.Domain;
using ToDoAppMongoDb.Services;

namespace ToDoAppMongoDb.Components.Models;

/// <summary>
/// Flat, editable view model. EditForm binds to one object, while the domain is polymorphic —
/// this class holds every possible field and <see cref="ToDomain"/> decides which ones are persisted.
/// Switching the type in the form keeps entered values around until save.
/// </summary>
public sealed class TaskFormModel : IValidatableObject
{
    public string? Id { get; set; }
    public int Version { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public TaskType Type { get; set; } = TaskType.Simple;

    [Required, StringLength(200)]
    public string Title { get; set; } = "";

    [StringLength(4000)]
    public string? Description { get; set; }

    public TodoStatus Status { get; set; } = TodoStatus.Todo;

    public TaskVisibility Visibility { get; set; } = TaskVisibility.Public;

    /// <summary>Bound to the "Private task" switch.</summary>
    public bool IsPrivate
    {
        get => Visibility == TaskVisibility.Private;
        set => Visibility = value ? TaskVisibility.Private : TaskVisibility.Public;
    }
    public List<string> Categories { get; set; } = [];
    public List<CustomFieldRow> CustomFields { get; set; } = [];

    // deadline / project
    public DateTime? DueDate { get; set; }
    [Range(1, 5)] public int Priority { get; set; } = 3;
    public DateTime? ReminderAt { get; set; }

    // project
    [StringLength(100)] public string? Project { get; set; }
    [Range(0, 10000)] public double? EstimatedHours { get; set; }

    // checklist
    public List<ChecklistRow> Items { get; set; } = [];

    public bool IsNew => string.IsNullOrEmpty(Id);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Type == TaskType.Deadline && DueDate is null)
            yield return new("A deadline task needs a due date.", [nameof(DueDate)]);

        if (Type == TaskType.Project && string.IsNullOrWhiteSpace(Project))
            yield return new("A project task needs a project name.", [nameof(Project)]);

        if (Type == TaskType.Checklist && !Items.Any(i => !string.IsNullOrWhiteSpace(i.Text)))
            yield return new("A checklist needs at least one item.", [nameof(Items)]);

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in CustomFields.Where(r => !string.IsNullOrWhiteSpace(r.Key) || !string.IsNullOrWhiteSpace(r.Value)))
        {
            var key = row.Key.Trim();
            if (!TaskRepository.CustomKeyRegex().IsMatch(key))
                yield return new($"Custom field name '{key}' is invalid (letters, digits, underscore; max 50).", [nameof(CustomFields)]);
            else if (!keys.Add(key))
                yield return new($"Custom field '{key}' is defined twice.", [nameof(CustomFields)]);
        }
    }

    public static TaskFormModel FromDomain(TaskItem t)
    {
        var m = new TaskFormModel
        {
            Id = t.Id,
            Version = t.Version,
            CreatedAt = t.CreatedAt,
            CompletedAt = t.CompletedAt,
            Type = t.Kind,
            Title = t.Title,
            Description = t.Description,
            Status = t.Status,
            Visibility = t.Visibility,
            Categories = [.. t.Categories],
            CustomFields = t.Custom?.Select(kv => new CustomFieldRow { Key = kv.Key, Value = kv.Value }).ToList() ?? []
        };

        switch (t)
        {
            case DeadlineTask d:
                m.DueDate = d.DueDate;
                m.Priority = d.Priority;
                m.ReminderAt = d.ReminderAt?.ToLocalTime();
                break;
            case ProjectTask p:
                m.Project = p.Project;
                m.Priority = p.Priority;
                m.DueDate = p.DueDate;
                m.EstimatedHours = p.EstimatedHours;
                break;
            case ChecklistTask c:
                m.Items = c.Items.Select(i => new ChecklistRow { Text = i.Text, Done = i.Done }).ToList();
                break;
        }

        return m;
    }

    public TaskItem ToDomain()
    {
        TaskItem t = Type switch
        {
            TaskType.Simple => new SimpleTask(),
            TaskType.Deadline => new DeadlineTask
            {
                DueDate = DueDate ?? DateTime.UtcNow.Date,
                Priority = Priority,
                ReminderAt = ReminderAt?.ToUniversalTime()
            },
            TaskType.Project => new ProjectTask
            {
                Project = Project ?? "",
                Priority = Priority,
                DueDate = DueDate,
                EstimatedHours = EstimatedHours
            },
            TaskType.Checklist => new ChecklistTask
            {
                Items = Items.Select(i => new ChecklistItem { Text = i.Text, Done = i.Done }).ToList()
            },
            _ => throw new ArgumentOutOfRangeException()
        };

        t.Id = Id;
        t.Version = Version;
        t.CreatedAt = CreatedAt;
        t.CompletedAt = CompletedAt;
        t.Title = Title;
        t.Description = Description;
        t.Status = Status;
        t.Visibility = Visibility;
        t.Categories = [.. Categories];

        var custom = CustomFields
            .Where(r => !string.IsNullOrWhiteSpace(r.Key))
            .ToDictionary(r => r.Key.Trim(), r => r.Value.Trim());
        t.Custom = custom.Count == 0 ? null : custom;

        return t;
    }
}

public sealed class CustomFieldRow
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class ChecklistRow
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}
