namespace ToDoAppMongoDb.Components.Shared;

/// <summary>Header badge showing whether the change stream (live updates) is connected.</summary>
public partial class LiveIndicator
{
    private bool _live;

    protected override void OnInitialized()
    {
        _live = ChangeFeed.IsLive;
        ChangeFeed.LiveChanged += OnLiveChanged;
    }

    // Raised on the change-feed thread → marshal to the component.
    private void OnLiveChanged(bool live) => _ = InvokeAsync(() =>
    {
        _live = live;
        StateHasChanged();
    });

    public void Dispose()
    {
        ChangeFeed.LiveChanged -= OnLiveChanged;
        GC.SuppressFinalize(this);
    }
}
