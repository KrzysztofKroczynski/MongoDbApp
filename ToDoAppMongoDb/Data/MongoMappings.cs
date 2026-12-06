using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Data;

/// <summary>
/// Global BSON serialization setup. Must run once before any MongoClient / class map is used.
/// </summary>
public static class MongoMappings
{
    private static int _registered;

    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 1) return;

        var pack = new ConventionPack
        {
            new CamelCaseElementNameConvention(),
            new EnumRepresentationConvention(BsonType.String),
            new IgnoreIfNullConvention(true),
            // Unknown fields (old schema versions, manual edits) don't break deserialization.
            new IgnoreExtraElementsConvention(true)
        };
        ConventionRegistry.Register("todoapp", pack, t => t.Namespace == typeof(TaskItem).Namespace);

        // Discriminator stored as  type: "deadline"  instead of default  _t: "DeadlineTask".
        BsonSerializer.RegisterDiscriminatorConvention(typeof(TaskItem), new ScalarDiscriminatorConvention(Fields.Type));
    }
}
