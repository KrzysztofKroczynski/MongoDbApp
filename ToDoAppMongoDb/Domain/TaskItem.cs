using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson.Serialization.Options;

namespace ToDoAppMongoDb.Domain;

/// <summary>
/// Base of the polymorphic task hierarchy. All subtypes live in the single "tasks" collection,
/// distinguished by the "type" discriminator field (see MongoMappings).
/// Subtypes: <see cref="SimpleTask"/>, <see cref="DeadlineTask"/>, <see cref="ProjectTask"/>, <see cref="ChecklistTask"/>.
/// </summary>
[BsonKnownTypes(typeof(SimpleTask), typeof(DeadlineTask), typeof(ProjectTask), typeof(ChecklistTask))]
public abstract class TaskItem
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string? Id { get; set; }

    /// <summary>Shard key prefix ({ visibility: 1, _id: 1 }); decides which shard stores the document.</summary>
    public TaskVisibility Visibility { get; set; } = TaskVisibility.Public;

    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public TodoStatus Status { get; set; } = TodoStatus.Todo;
    public List<string> Categories { get; set; } = [];

    /// <summary>
    /// User-defined ad-hoc fields. Stored with the MongoDB "attribute pattern" as  custom: [ { k, v }, ... ]
    /// instead of { key: value }: arbitrary key names can't be indexed, fixed paths custom.k / custom.v can
    /// (full-text search over names and values, $elemMatch filters).
    /// </summary>
    [BsonDictionaryOptions(DictionaryRepresentation.ArrayOfDocuments)]
    public Dictionary<string, string>? Custom { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    /// <summary>Optimistic concurrency token, incremented on every write.</summary>
    public int Version { get; set; }

    [BsonIgnore]
    public abstract TaskType Kind { get; }

    // Convenience accessors for UI; null when the type doesn't have the field.
    [BsonIgnore] public virtual int? PriorityValue => null;
    [BsonIgnore] public virtual DateTime? DueDateValue => null;

    [BsonIgnore]
    public bool IsOverdue => Status != TodoStatus.Done && DueDateValue is { } due && due < DateTime.UtcNow.Date;
}
