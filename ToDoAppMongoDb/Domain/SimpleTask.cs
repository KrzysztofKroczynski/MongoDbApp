using MongoDB.Bson.Serialization.Attributes;

namespace ToDoAppMongoDb.Domain;

/// <summary>Just a title, description and categories — no extra fields.</summary>
[BsonDiscriminator(TaskTypeNames.Simple)]
public sealed class SimpleTask : TaskItem
{
    public override TaskType Kind => TaskType.Simple;
}
