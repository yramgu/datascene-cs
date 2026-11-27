using System.Text.Json.Nodes;

namespace DataScene.Core.State;

/// <summary>
/// Undo/redo as snapshots: each step holds the project before and after an edit (as Qt's QUndoStack in the
/// Python app). Steps with the same merge key, pushed within <see cref="MergeWindow"/>, become one step (a tab
/// dragged across several places); a merged step that ends where it began disappears.
/// </summary>
public sealed class UndoStack
{
    public static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(2);

    private sealed class Step(string text, JsonObject before, JsonObject after, string? mergeKey, DateTime when)
    {
        public string Text { get; } = text;
        public JsonObject Before { get; } = before;
        public JsonObject After { get; set; } = after;
        public string? MergeKey { get; } = mergeKey;
        public DateTime When { get; set; } = when;
    }

    private readonly List<Step> steps = [];
    private readonly Action<JsonObject> apply;
    private int index;       // steps[..index] are done
    private int cleanIndex;  // the saved state; -1 when it can no longer be reached
    private bool wasClean = true;

    /// <param name="apply">Makes the project equal to a snapshot (undo and redo call it).</param>
    public UndoStack(Action<JsonObject> apply) => this.apply = apply;

    /// <summary>Anything changed (for menus and buttons).</summary>
    public event Action? Changed;

    /// <summary>The stack reached or left its saved state.</summary>
    public event Action<bool>? CleanChanged;

    /// <summary>For tests: the clock merges compare against.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    public int Count => steps.Count;
    public int Index => index;
    public bool CanUndo => index > 0;
    public bool CanRedo => index < steps.Count;
    public string UndoText => CanUndo ? steps[index - 1].Text : "";
    public string RedoText => CanRedo ? steps[index].Text : "";
    public bool IsClean => index == cleanIndex;

    /// <summary>The steps' names, oldest first, and how many are done (Edit › Undo history).</summary>
    public IReadOnlyList<string> History => steps.Select(s => s.Text).ToList();

    /// <summary>Record an edit that is already applied.</summary>
    public void Push(string text, JsonObject before, JsonObject after, string? mergeKey = null)
    {
        if (index < steps.Count)
        {
            steps.RemoveRange(index, steps.Count - index);
            if (cleanIndex > index) cleanIndex = -1;
        }
        var now = Clock();
        var top = index > 0 ? steps[index - 1] : null;
        if (top is not null && mergeKey is not null && top.MergeKey == mergeKey && index != cleanIndex
            && now - top.When <= MergeWindow)
        {
            top.After = after;
            top.When = now;
            if (JsonNode.DeepEquals(top.After, top.Before))
            {
                steps.RemoveAt(--index);  // the merged step changes nothing
                if (cleanIndex > index) cleanIndex = -1;
            }
        }
        else
        {
            steps.Add(new Step(text, before, after, mergeKey, now));
            index++;
        }
        Notify();
    }

    public void Undo()
    {
        if (!CanUndo) return;
        index--;
        apply(steps[index].Before);
        Notify();
    }

    public void Redo()
    {
        if (!CanRedo) return;
        apply(steps[index].After);
        index++;
        Notify();
    }

    public void SetClean()
    {
        cleanIndex = index;
        Notify();
    }

    public void Clear()
    {
        steps.Clear();
        index = 0;
        cleanIndex = 0;
        Notify();
    }

    private void Notify()
    {
        Changed?.Invoke();
        if (IsClean != wasClean)
        {
            wasClean = IsClean;
            CleanChanged?.Invoke(wasClean);
        }
    }
}
