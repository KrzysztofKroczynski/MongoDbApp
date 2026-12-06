using MongoDB.Bson.Serialization.Attributes;

namespace ToDoAppMongoDb.Domain;

/// <summary>A task with a due date, priority and optional reminder.</summary>
[BsonDiscriminator(TaskTypeNames.Deadline)]
public sealed class DeadlineTask : TaskItem
{
    /// <summary>Date-only, stored as UTC midnight.</summary>
    public DateTime DueDate { get; set; }

    /// <summary>1 (low) – 5 (critical).</summary>
    public int Priority { get; set; } = 3;

    public DateTime? ReminderAt { get; set; }

    public override TaskType Kind => TaskType.Deadline;
    public override int? PriorityValue => Priority;
    public override DateTime? DueDateValue => DueDate;
}
