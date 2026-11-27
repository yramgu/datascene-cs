namespace DataScene.App.Services;

/// <summary>
/// In-page dialogs (the mockup's card dialogs): a message with buttons, a text prompt, or a choice from a list.
/// One at a time; each call returns when the user answers.
/// </summary>
public sealed class Dialogs
{
    public sealed class Request
    {
        public required string Title { get; init; }
        public string Message { get; init; } = "";

        /// <summary>An image shown left of the message (a page URL, e.g. the app icon in About).</summary>
        public string? Image { get; init; }

        /// <summary>A bold line above the message (About: the app name and version).</summary>
        public string? Heading { get; init; }

        public required IReadOnlyList<string> Buttons { get; init; }
        public string? Primary { get; init; }
        public string? InputLabel { get; init; }
        public string Input { get; set; } = "";
        public IReadOnlyList<string>? Choices { get; init; }
        public string? Choice { get; set; }
        internal TaskCompletionSource<string> Done { get; } = new();
    }

    public Request? Current { get; private set; }

    public event Action? Changed;

    private async Task<Request> Show(Request r)
    {
        while (Current is not null) await Current.Done.Task;  // queue behind an open dialog
        Current = r;
        Changed?.Invoke();
        await r.Done.Task;
        return r;
    }

    /// <summary>The button clicked ("" when closed with Esc or ✕).</summary>
    public async Task<string> Ask(string title, string message, IReadOnlyList<string> buttons, string? primary = null) =>
        await (await Show(new Request { Title = title, Message = message, Buttons = buttons, Primary = primary })).Done.Task;

    public Task Inform(string title, string message) => Ask(title, message, ["OK"], "OK");

    /// <summary>A message with an image and a bold heading (Help › About).</summary>
    public async Task Inform(string title, string heading, string message, string image) =>
        await (await Show(new Request { Title = title, Heading = heading, Message = message, Image = image, Buttons = ["OK"], Primary = "OK" })).Done.Task;

    public async Task<bool> Confirm(string title, string message, string yes = "Yes", string no = "No") =>
        await Ask(title, message, [no, yes], yes) == yes;

    /// <summary>The text entered, or null when cancelled.</summary>
    public async Task<string?> Prompt(string title, string label, string value, string ok = "OK")
    {
        var r = await Show(new Request
        {
            Title = title, InputLabel = label, Input = value, Buttons = ["Cancel", ok], Primary = ok,
        });
        return await r.Done.Task == ok ? r.Input : null;
    }

    /// <summary>The item chosen, or null when cancelled.</summary>
    public async Task<string?> Choose(string title, string message, IReadOnlyList<string> choices, string ok = "OK")
    {
        var r = await Show(new Request
        {
            Title = title, Message = message, Choices = choices, Choice = choices.FirstOrDefault(),
            Buttons = ["Cancel", ok], Primary = ok,
        });
        return await r.Done.Task == ok ? r.Choice : null;
    }

    public void Finish(string button)
    {
        var r = Current;
        if (r is null) return;
        Current = null;
        Changed?.Invoke();
        r.Done.TrySetResult(button);
    }
}
