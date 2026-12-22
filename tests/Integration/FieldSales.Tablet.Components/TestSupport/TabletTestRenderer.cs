using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace FieldSales.Tablet.Components.Tests;

internal sealed class TabletTestNavigation : NavigationManager
{
    public List<string> Destinations { get; } = [];

    public TabletTestNavigation(string initialUri = "http://localhost/home") =>
        Initialize("http://localhost/", initialUri);

    protected override void NavigateToCore(string uri, bool forceLoad) => Destinations.Add(uri);

    protected override void NavigateToCore(string uri, NavigationOptions options) => Destinations.Add(uri);
}

/// <summary>Records the tablet's dialog calls (wwwroot/tablet-dialog.js): which dialogs are open, by element id.</summary>
internal sealed class DialogJsRuntime : IJSRuntime
{
    private readonly HashSet<string> open = [];
    public List<string> Calls { get; } = [];
    /// <summary>The element ids tablet-focus.js was asked to focus, in order.</summary>
    public List<string> Focused { get; } = [];
    /// <summary>Each tabletFocus.to(target, fallback) call in order.</summary>
    public List<(string Target, string? Fallback)> FocusCalls { get; } = [];
    public bool IsOpen => open.Count > 0;
    public IReadOnlyCollection<string> OpenIds => open;

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, default, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken ct, object?[]? args)
    {
        Calls.Add(identifier);
        string id = args?.FirstOrDefault()?.ToString() ?? "";
        string? fallback = args is { Length: > 1 } ? args[1]?.ToString() : null;
        if (identifier == "tabletDialog.open") open.Add(id);
        else if (identifier == "tabletDialog.close") open.Remove(id);
        else if (identifier == "tabletFocus.to")
        {
            Focused.Add(id);
            FocusCalls.Add((id, fallback));
        }
        return ValueTask.FromResult(default(TValue)!);
    }
}

internal sealed class TabletTestRenderer(IServiceProvider services, ILoggerFactory logger) : Renderer(services, logger)
{
    public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

    public List<Exception> Errors { get; } = [];

    protected override void HandleException(Exception exception) => Errors.Add(exception);

    protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;

    public int Attach(Type componentType) => AssignRootComponentId(InstantiateComponent(componentType));

    public Task Open(int id, Dictionary<string, object?> parameters) =>
        RenderRootComponentAsync(id, ParameterView.FromDictionary(parameters));

    public void Remove(int id) => RemoveRootComponent(id);

    public async Task UntilAsync(Func<bool> predicate, TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        while (!await Dispatcher.InvokeAsync(predicate))
        {
            await Task.Delay(10, cts.Token);
        }
    }

    private RenderTreeFrame[] Frames(int id)
    {
        ArrayRange<RenderTreeFrame> frames = GetCurrentRenderTreeFrames(id);
        return frames.Array.Take(frames.Count).ToArray();
    }

    private static string TextOf(IEnumerable<RenderTreeFrame> frames) => WebUtility.HtmlDecode(string.Concat(frames
        .Where(frame => frame.FrameType is RenderTreeFrameType.Text or RenderTreeFrameType.Markup)
        .Select(frame => frame.FrameType == RenderTreeFrameType.Text ? frame.TextContent : frame.MarkupContent)));

    public string Text(int id) => string.Concat(Frames(id).Select(frame => frame.FrameType switch
    {
        RenderTreeFrameType.Text => WebUtility.HtmlDecode(frame.TextContent),
        RenderTreeFrameType.Markup => WebUtility.HtmlDecode(frame.MarkupContent),
        RenderTreeFrameType.Component => Text(frame.ComponentId),
        _ => ""
    }));

    public string TextWithinClass(int id, string className) =>
        FindTextWithinClass(id, className) ?? throw new InvalidOperationException($"Rendered element .{className} was not found.");

    private string? FindTextWithinClass(int id, string className)
    {
        RenderTreeFrame[] frames = Frames(id);
        for (int index = 0; index < frames.Length; index++)
        {
            if (frames[index].FrameType == RenderTreeFrameType.Component &&
                FindTextWithinClass(frames[index].ComponentId, className) is { } inner)
            {
                return inner;
            }

            if (frames[index].FrameType != RenderTreeFrameType.Element)
            {
                continue;
            }

            RenderTreeFrame[] children = frames.Skip(index + 1).Take(frames[index].ElementSubtreeLength - 1).ToArray();
            if (!children.TakeWhile(frame => frame.FrameType == RenderTreeFrameType.Attribute)
                .Any(frame => frame.AttributeName == "class" && frame.AttributeValue?.ToString() == className))
            {
                continue;
            }

            return TextOf(children);
        }

        return null;
    }

    /// <summary>Every value of this attribute, in document order, child components included.</summary>
    public IReadOnlyList<string> AttributeValues(int id, string name) => Frames(id)
        .SelectMany(frame => frame.FrameType == RenderTreeFrameType.Component
            ? AttributeValues(frame.ComponentId, name)
            : frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == name
                ? [frame.AttributeValue?.ToString() ?? ""]
                : [])
        .ToArray();

    public IReadOnlyList<string> Buttons(int id) => Events(id).Select(e => e.Text).ToArray();

    public Task Click(int id, string text, int occurrence = 0) => DispatchEventAsync(
        Events(id).Where(e => e.Text == text).ElementAt(occurrence).Event, null, EventArgs.Empty);

    /// <summary>Clicks the first button whose text contains <paramref name="text"/>, e.g. a search result naming a product.</summary>
    public Task ClickContaining(int id, string text) => DispatchEventAsync(
        Events(id).First(e => e.Text.Contains(text, StringComparison.Ordinal)).Event, null, EventArgs.Empty);

    public Task ClickLink(int id, string text) => DispatchEventAsync(
        Events(id, "a").First(e => e.Text.Contains(text, StringComparison.Ordinal)).Event, null, EventArgs.Empty);

    /// <summary>Clicks the button whose accessible name (aria-label) is <paramref name="label"/>.</summary>
    public Task ClickLabelled(int id, string label) => DispatchEventAsync(
        ElementAttributes(id, attributes =>
                attributes.Any(a => a.AttributeName == "aria-label" && a.AttributeValue?.ToString() == label) &&
                attributes.Any(a => a.AttributeName == "onclick"))
            .Single(a => a.AttributeName == "onclick").AttributeEventHandlerId,
        null,
        EventArgs.Empty);

    /// <summary>The button whose aria-label is <paramref name="label"/>: its attributes by name.</summary>
    public IReadOnlyDictionary<string, string> LabelledButton(int id, string label) =>
        LabelledButtonFrames(id, label)
            .Where(frame => frame.FrameType == RenderTreeFrameType.Attribute)
            .ToDictionary(frame => frame.AttributeName, frame => frame.AttributeValue?.ToString() ?? "");

    /// <summary>An attribute of the element whose accessible name (aria-label) is <paramref name="label"/>, or null when absent.</summary>
    public string? LabelledAttribute(int id, string label, string name) =>
        ElementAttributes(id, attributes => attributes.Any(a => a.AttributeName == "aria-label" && a.AttributeValue?.ToString() == label))
            .FirstOrDefault(a => a.AttributeName == name).AttributeValue?.ToString();

    /// <summary>The value of an attribute on the button whose text is <paramref name="text"/>, or null when absent.</summary>
    public string? ButtonAttribute(int id, string text, string name) =>
        FindButtonFrames(id, text) is { } button
            ? button.FirstOrDefault(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == name).AttributeValue?.ToString()
            : throw new InvalidOperationException($"Button {text} was not found.");

    public IReadOnlyList<string> AttributeNamesOnButton(int id, string text) =>
        FindButtonFrames(id, text) is { } button
            ? button.Where(frame => frame.FrameType == RenderTreeFrameType.Attribute).Select(frame => frame.AttributeName).ToArray()
            : throw new InvalidOperationException($"Button {text} was not found.");

    private RenderTreeFrame[]? FindButtonFrames(int id, string text)
    {
        RenderTreeFrame[] frames = Frames(id);
        for (int index = 0; index < frames.Length; index++)
        {
            if (frames[index].FrameType == RenderTreeFrameType.Component &&
                FindButtonFrames(frames[index].ComponentId, text) is { } inner)
            {
                return inner;
            }

            if (frames[index].FrameType != RenderTreeFrameType.Element || frames[index].ElementName != "button")
            {
                continue;
            }

            RenderTreeFrame[] button = frames.Skip(index + 1).Take(frames[index].ElementSubtreeLength - 1).ToArray();
            if (TextOf(button) == text)
            {
                return button;
            }
        }

        return null;
    }

    /// <summary>The value attribute of the element with this id.</summary>
    public string? Value(int id, string elementId) =>
        ElementAttributes(id, attributes => attributes.Any(a => a.AttributeName == "id" && a.AttributeValue?.ToString() == elementId))
            .FirstOrDefault(a => a.AttributeName == "value").AttributeValue?.ToString();

    public string InputValue(int id, string inputId) => Value(id, inputId) ?? "";

    /// <summary>Raises the input event of the element (input or textarea) with this id.</summary>
    public Task Type(int id, string elementId, string text) => DispatchEventAsync(
        ElementAttributes(id, attributes => attributes.Any(a => a.AttributeName == "id" && a.AttributeValue?.ToString() == elementId))
            .Single(a => a.AttributeName == "oninput").AttributeEventHandlerId,
        null,
        new ChangeEventArgs { Value = text });

    /// <summary>Raises the change event of the input element with this id.</summary>
    public Task Change(int id, string elementId, object? value) => DispatchEventAsync(
        ElementAttributes(id, attributes => attributes.Any(a => a.AttributeName == "id" && a.AttributeValue?.ToString() == elementId))
            .Single(a => a.AttributeName == "onchange").AttributeEventHandlerId,
        null,
        new ChangeEventArgs { Value = value });

    private RenderTreeFrame[] LabelledButtonFrames(int id, string label) =>
        FindLabelledButtonFrames(id, label) ?? throw new InvalidOperationException($"Button labelled {label} was not found.");

    private RenderTreeFrame[]? FindLabelledButtonFrames(int id, string label)
    {
        RenderTreeFrame[] frames = Frames(id);
        for (int index = 0; index < frames.Length; index++)
        {
            if (frames[index].FrameType == RenderTreeFrameType.Component &&
                FindLabelledButtonFrames(frames[index].ComponentId, label) is { } inner)
            {
                return inner;
            }

            if (frames[index].FrameType != RenderTreeFrameType.Element || frames[index].ElementName != "button")
            {
                continue;
            }

            RenderTreeFrame[] button = frames.Skip(index + 1).Take(frames[index].ElementSubtreeLength - 1).ToArray();
            if (button.Any(frame =>
                    frame.FrameType == RenderTreeFrameType.Attribute &&
                    frame.AttributeName == "aria-label" &&
                    frame.AttributeValue?.ToString() == label))
            {
                return button;
            }
        }

        return null;
    }

    private RenderTreeFrame[] ElementAttributes(int id, Func<RenderTreeFrame[], bool> match) =>
        FindAttributes(id, match) ?? throw new InvalidOperationException("The element was not found.");

    private RenderTreeFrame[]? FindAttributes(int id, Func<RenderTreeFrame[], bool> match)
    {
        RenderTreeFrame[] frames = Frames(id);
        for (int index = 0; index < frames.Length; index++)
        {
            if (frames[index].FrameType == RenderTreeFrameType.Component &&
                FindAttributes(frames[index].ComponentId, match) is { } inner)
            {
                return inner;
            }

            if (frames[index].FrameType != RenderTreeFrameType.Element)
            {
                continue;
            }

            RenderTreeFrame[] attributes = frames.Skip(index + 1).Take(frames[index].ElementSubtreeLength - 1)
                .TakeWhile(f => f.FrameType == RenderTreeFrameType.Attribute).ToArray();
            if (match(attributes))
            {
                return attributes;
            }
        }

        return null;
    }

    /// <summary>The rendered tree as HTML-like markup, child components inlined and event handlers and Blazor's own flags left out, for checks on
    /// structure such as which elements sit inside a list.</summary>
    public string Markup(int id)
    {
        System.Text.StringBuilder html = new();
        RenderTreeFrame[] frames = Frames(id);
        Write(0, frames.Length);
        return html.ToString();

        void Write(int from, int to)
        {
            for (int at = from; at < to; at++)
            {
                RenderTreeFrame frame = frames[at];
                switch (frame.FrameType)
                {
                    case RenderTreeFrameType.Element:
                        html.Append('<').Append(frame.ElementName);
                        int end = at + frame.ElementSubtreeLength, child = at + 1;
                        for (; child < end && frames[child].FrameType == RenderTreeFrameType.Attribute; child++)
                        {
                            if (frames[child].AttributeValue is MulticastDelegate or EventCallback) continue;
                            if (frames[child].AttributeEventHandlerId != 0) continue;
                            if (frames[child].AttributeName.StartsWith("__internal_", StringComparison.Ordinal)) continue;
                            html.Append(' ').Append(frames[child].AttributeName).Append("=\"").Append(frames[child].AttributeValue).Append('"');
                        }
                        html.Append('>');
                        Write(child, end);
                        html.Append("</").Append(frame.ElementName).Append('>');
                        at = end - 1;
                        break;
                    case RenderTreeFrameType.Text: html.Append(frame.TextContent); break;
                    case RenderTreeFrameType.Markup: html.Append(frame.MarkupContent); break;
                    case RenderTreeFrameType.Component: html.Append(Markup(frame.ComponentId)); break;
                }
            }
        }
    }

    /// <summary>Raises a keydown on the button whose text is <paramref name="text"/>.</summary>
    public Task KeyDown(int id, string text, string key) => DispatchEventAsync(
        Handlers(id, "button", "onkeydown").First(e => e.Text == text).Event, null, new KeyboardEventArgs { Key = key });

    /// <summary>Every rendered &lt;dialog&gt;, child components included: its attributes, and the text of the buttons it marks
    /// data-dialog-cancel (what Escape takes) and autofocus (what has focus when it opens).</summary>
    public IReadOnlyList<RenderedDialog> Dialogs(int id)
    {
        List<RenderedDialog> dialogs = [];
        RenderTreeFrame[] frames = Frames(id);
        for (int index = 0; index < frames.Length; index++)
        {
            if (frames[index].FrameType == RenderTreeFrameType.Component) dialogs.AddRange(Dialogs(frames[index].ComponentId));
            if (frames[index].FrameType != RenderTreeFrameType.Element || frames[index].ElementName != "dialog") continue;

            RenderTreeFrame[] dialog = frames.Skip(index + 1).Take(frames[index].ElementSubtreeLength - 1).ToArray();
            Dictionary<string, string> attributes = dialog.TakeWhile(frame => frame.FrameType == RenderTreeFrameType.Attribute)
                .ToDictionary(frame => frame.AttributeName, frame => frame.AttributeValue?.ToString() ?? "");
            List<string> cancel = [], autofocus = [];
            for (int at = 0; at < dialog.Length; at++)
            {
                if (dialog[at].FrameType != RenderTreeFrameType.Element) continue;
                RenderTreeFrame[] element = dialog.Skip(at + 1).Take(dialog[at].ElementSubtreeLength - 1).ToArray();
                string[] names = [.. element.TakeWhile(frame => frame.FrameType == RenderTreeFrameType.Attribute).Select(frame => frame.AttributeName)];
                string label = dialog[at].ElementName == "button" ? TextOf(element) : "#" + element.FirstOrDefault(frame => frame.AttributeName == "id").AttributeValue;
                if (names.Contains("data-dialog-cancel")) cancel.Add(label);
                if (names.Contains("autofocus")) autofocus.Add(label);
            }
            dialogs.Add(new(attributes, cancel, autofocus));
        }
        return dialogs;
    }

    private IEnumerable<(string Text, ulong Event)> Events(int id, string element = "button") => Handlers(id, element, "onclick");

    private IEnumerable<(string Text, ulong Event)> Handlers(int id, string element, string handler)
    {
        RenderTreeFrame[] frames = Frames(id);
        for (int index = 0; index < frames.Length; index++)
        {
            if (frames[index].FrameType == RenderTreeFrameType.Component)
            {
                foreach ((string Text, ulong Event) child in Handlers(frames[index].ComponentId, element, handler))
                {
                    yield return child;
                }
            }

            if (frames[index].FrameType != RenderTreeFrameType.Element || frames[index].ElementName != element)
            {
                continue;
            }

            RenderTreeFrame[] children = frames.Skip(index + 1).Take(frames[index].ElementSubtreeLength - 1).ToArray();
            RenderTreeFrame[] click = [.. children.Where(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == handler)];
            if (click.Length == 1)
            {
                yield return (TextOf(children), click[0].AttributeEventHandlerId);
            }
        }
    }
}

internal sealed record RenderedDialog(IReadOnlyDictionary<string, string> Attributes, IReadOnlyList<string> Cancel, IReadOnlyList<string> Autofocus)
{
    public string Id => Attributes["id"];
    public string Class => Attributes.GetValueOrDefault("class", "");
    public string? Role => Attributes.GetValueOrDefault("role");
}
