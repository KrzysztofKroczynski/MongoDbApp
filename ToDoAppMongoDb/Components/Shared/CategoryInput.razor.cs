using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace ToDoAppMongoDb.Components.Shared;

/// <summary>Tag-style category editor with autocomplete from existing categories. Mutates the bound list in place.</summary>
public partial class CategoryInput
{
    [Parameter, EditorRequired] public List<string> Value { get; set; } = [];
    [Parameter] public EventCallback<List<string>> ValueChanged { get; set; }
    [Parameter] public IReadOnlyList<string> Suggestions { get; set; } = [];

    private readonly string _listId = "cats-" + Guid.NewGuid().ToString("N")[..8];
    private string _draft = "";

    private async Task OnKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Enter") await AddDraft();
    }

    private async Task AddDraft()
    {
        foreach (var part in _draft.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var c = part.ToLowerInvariant();
            if (!Value.Contains(c)) Value.Add(c);
        }

        _draft = "";
        await ValueChanged.InvokeAsync(Value);
    }

    private async Task Remove(string c)
    {
        Value.Remove(c);
        await ValueChanged.InvokeAsync(Value);
    }
}
