using MongoDB.Bson.Serialization.Attributes;

namespace ToDoAppMongoDb.Domain;

/// <summary>A task belonging to a project, with priority, optional due date and time estimate.</summary>
[BsonDiscriminator(TaskTypeNames.Project)]
public sealed class ProjectTask : TaskItem
{
    public string Project { get; set; } = "";

    /// <summary>1 (low) – 5 (critical).</summary>
    public int Priority { get; set; } = 3;

    /// <summary>Date-only, stored as UTC midnight.</summary>
    public DateTime? DueDate { get; set; }

    public double? EstimatedHours { get; set; }

    public override TaskType Kind => TaskType.Project;
    public override int? PriorityValue => Priority;
    public override DateTime? DueDateValue => DueDate;
}
