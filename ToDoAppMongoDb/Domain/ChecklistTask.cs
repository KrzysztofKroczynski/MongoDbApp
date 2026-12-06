using MongoDB.Bson.Serialization.Attributes;

namespace ToDoAppMongoDb.Domain;

/// <summary>A task with a list of sub-items, stored embedded in the document as  items: [ { text, done } ].</summary>
[BsonDiscriminator(TaskTypeNames.Checklist)]
public sealed class ChecklistTask : TaskItem
{
    public List<ChecklistItem> Items { get; set; } = [];

    public override TaskType Kind => TaskType.Checklist;
}

/// <summary>One entry of a <see cref="ChecklistTask"/>; has no id of its own (embedded, addressed by position).</summary>
public sealed class ChecklistItem
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}
