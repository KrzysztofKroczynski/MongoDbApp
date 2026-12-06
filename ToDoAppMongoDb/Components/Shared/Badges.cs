using System.Globalization;
using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Components.Shared;

/// <summary>Display helpers shared by badges and pages.</summary>
public static class Display
{
    public static string Label(this TodoStatus s) => s switch
    {
        TodoStatus.Todo => "To do",
        TodoStatus.InProgress => "In progress",
        TodoStatus.Done => "Done",
        _ => s.ToString()
    };

    public static string CssClass(this TodoStatus s) => s switch
    {
        TodoStatus.Todo => "text-bg-secondary",
        TodoStatus.InProgress => "text-bg-primary",
        TodoStatus.Done => "text-bg-success",
        _ => "text-bg-light"
    };

    public static TodoStatus Next(this TodoStatus s) => s switch
    {
        TodoStatus.Todo => TodoStatus.InProgress,
        TodoStatus.InProgress => TodoStatus.Done,
        _ => TodoStatus.Todo
    };

    public static string Label(this TaskType t) => t switch
    {
        TaskType.Simple => "Simple",
        TaskType.Deadline => "Deadline",
        TaskType.Project => "Project",
        TaskType.Checklist => "Checklist",
        _ => t.ToString()
    };

    public static string CssClass(this TaskType t) => t switch
    {
        TaskType.Simple => "type-simple",
        TaskType.Deadline => "type-deadline",
        TaskType.Project => "type-project",
        TaskType.Checklist => "type-checklist",
        _ => ""
    };

    public static string PriorityLabel(int p) => p switch
    {
        1 => "Low",
        2 => "Minor",
        3 => "Normal",
        4 => "High",
        5 => "Critical",
        _ => p.ToString(CultureInfo.InvariantCulture)
    };

    public static string PriorityCss(int p) => p switch
    {
        >= 5 => "text-bg-danger",
        4 => "text-bg-warning",
        3 => "text-bg-info",
        _ => "text-bg-light border"
    };

    /// <summary>Label for a raw status string coming from aggregation results.</summary>
    public static string StatusLabel(string raw) =>
        Enum.TryParse<TodoStatus>(raw, out var s) ? s.Label() : raw;

    public static string TypeLabel(string discriminator) => discriminator switch
    {
        TaskTypeNames.Simple => TaskType.Simple.Label(),
        TaskTypeNames.Deadline => TaskType.Deadline.Label(),
        TaskTypeNames.Project => TaskType.Project.Label(),
        TaskTypeNames.Checklist => TaskType.Checklist.Label(),
        _ => discriminator
    };

    public static string FormatDate(DateTime utcDate) => utcDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
