namespace ToDoAppMongoDb;

/// <summary>
/// Identifies this app instance in the header, so two copies running side by side (docker-compose: app-a, app-b)
/// are easy to tell apart. Both unset (the default) → plain header, no badge.
/// </summary>
public sealed class InstanceOptions
{
    public const string Section = "Instance";

    /// <summary>Short label shown as a badge next to the brand, e.g. "Instance A".</summary>
    public string? Name { get; set; }

    /// <summary>Any CSS color, e.g. "#4f46e5". Tints the header and colors the badge.</summary>
    public string? Color { get; set; }
}
