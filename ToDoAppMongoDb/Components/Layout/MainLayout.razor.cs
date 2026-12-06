namespace ToDoAppMongoDb.Components.Layout;

public partial class MainLayout
{
    private InstanceOptions Instance => InstanceOptionsAccessor.Value;

    /// <summary>Passes the instance color to CSS as a custom property; null keeps the default header.</summary>
    private string? HeaderStyle =>
        string.IsNullOrWhiteSpace(Instance.Color) ? null : $"--instance-color: {Instance.Color}";

    private string HeaderClass => HeaderStyle is null ? "app-header" : "app-header app-header--instance";
}
