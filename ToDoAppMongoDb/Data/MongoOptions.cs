namespace ToDoAppMongoDb.Data;

public sealed class MongoOptions
{
    public const string Section = "Mongo";

    public string ConnectionString { get; set; } = "mongodb://localhost:27017";
    public string Database { get; set; } = "todoapp";
    public string TasksCollection { get; set; } = "tasks";

    /// <summary>Insert demo data when the collection is empty (defaults to on in Development).</summary>
    public bool? SeedDemoData { get; set; }
}
