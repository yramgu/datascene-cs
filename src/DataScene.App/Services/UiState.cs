namespace DataScene.App.Services;

/// <summary>A field being dragged from the Data panel onto a slot or a filter box.</summary>
public sealed record DraggedField(string Dataset, string Field);

/// <summary>Page state that is not part of the project: drag and drop, the status line, the open menu.</summary>
public sealed class UiState
{
    private CancellationTokenSource? messageTimer;

    public event Action? Changed;

    public DraggedField? Dragging { get; private set; }

    /// <summary>A transient message in the status bar ("Saved …").</summary>
    public string? Message { get; private set; }

    /// <summary>Warnings of each plot's last drawing ("Showing the first 6 of 8 site values").</summary>
    public Dictionary<string, List<string>> Warnings { get; } = new();

    public string? OpenMenu { get; set; }

    /// <summary>The dialog with every chart type (Plot settings › More) is open; Esc closes it.</summary>
    public bool ChartPickerOpen { get; set; }

    /// <summary>The table panel under the plot shows only its header bar.</summary>
    public bool TableCollapsed { get; private set; }

    public void SetTableCollapsed(bool collapsed)
    {
        TableCollapsed = collapsed;
        Changed?.Invoke();
    }

    public void StartDrag(string dataset, string field)
    {
        Dragging = new DraggedField(dataset, field);
        Changed?.Invoke();
    }

    public void EndDrag()
    {
        if (Dragging is null) return;
        Dragging = null;
        Changed?.Invoke();
    }

    public void ShowMessage(string text, int ms = 5000)
    {
        messageTimer?.Cancel();
        Message = text;
        Changed?.Invoke();
        var cts = messageTimer = new CancellationTokenSource();
        _ = Task.Delay(ms, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            Message = null;
            Changed?.Invoke();
        }, TaskScheduler.Default);  // listeners marshal to the page (InvokeAsync)
    }

    public void Refresh() => Changed?.Invoke();
}
