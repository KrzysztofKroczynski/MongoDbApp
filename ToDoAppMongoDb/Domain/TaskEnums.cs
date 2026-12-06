namespace ToDoAppMongoDb.Domain;

/// <summary>Kind of task. Each value maps to a document shape (discriminator value in the "type" field).</summary>
public enum TaskType
{
    Simple,
    Deadline,
    Project,
    Checklist
}

/// <summary>Named TodoStatus to avoid clashing with System.Threading.Tasks.TaskStatus. Stored as string.</summary>
public enum TodoStatus
{
    Todo,
    InProgress,
    Done
}

/// <summary>
/// First field of the shard key. Zone sharding pins every "Private" document to the private shard
/// (see docker/mongo-init/src/init-cluster.ts, where the same names appear as the Visibility type);
/// everything else lives on the public shard.
/// </summary>
public enum TaskVisibility
{
    Public,
    Private
}

public enum TaskSort
{
    DueDateAsc,
    PriorityDesc,
    CreatedDesc,
    TitleAsc
}

public static class TaskTypeNames
{
    // Discriminator values stored in MongoDB "type" field.
    public const string Simple = "simple";
    public const string Deadline = "deadline";
    public const string Project = "project";
    public const string Checklist = "checklist";

    public static string ToDiscriminator(this TaskType type) => type switch
    {
        TaskType.Simple => Simple,
        TaskType.Deadline => Deadline,
        TaskType.Project => Project,
        TaskType.Checklist => Checklist,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };
}

/// <summary>BSON field names used in string-based filters/pipelines (fields that live only on derived types).</summary>
public static class Fields
{
    public const string Id = "_id";
    public const string Type = "type";
    public const string Visibility = "visibility";
    public const string Title = "title";
    public const string Description = "description";
    public const string Status = "status";
    public const string Categories = "categories";
    public const string Custom = "custom";
    public const string CustomKey = "custom.k";
    public const string CustomValue = "custom.v";
    public const string CreatedAt = "createdAt";
    public const string UpdatedAt = "updatedAt";
    public const string CompletedAt = "completedAt";
    public const string Version = "version";
    public const string DueDate = "dueDate";
    public const string Priority = "priority";
    public const string ReminderAt = "reminderAt";
    public const string Project = "project";
    public const string EstimatedHours = "estimatedHours";
    public const string Items = "items";
}

/// <summary>
/// Field references for aggregation expressions. In MQL a value "$name" means "the value of field name"
/// (e.g. { $group: { _id: "$project" } }), while filters and sort keys use the plain name from <see cref="Fields"/>.
/// </summary>
public static class FieldRefs
{
    public const string Status = $"${Fields.Status}";
    public const string Type = $"${Fields.Type}";
    public const string Priority = $"${Fields.Priority}";
    public const string Project = $"${Fields.Project}";
    public const string EstimatedHours = $"${Fields.EstimatedHours}";
    public const string Categories = $"${Fields.Categories}";
    public const string CompletedAt = $"${Fields.CompletedAt}";
    public const string Items = $"${Fields.Items}";
}
