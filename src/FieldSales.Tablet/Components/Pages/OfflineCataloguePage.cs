using FieldSales.Tablet.Core;
using FieldSales.Catalogue.Contracts;
using Microsoft.AspNetCore.Components;

namespace FieldSales.Tablet.Components.Pages;

/// <summary>Offline reads use the current rep and the same 24-hour guard as Home, including after resume. A page left open over
/// midnight in Ireland reads again too, so the prices it shows are the day's (WI-059 D4).</summary>
public abstract class OfflineCataloguePage : ComponentBase, IDisposable
{
    [Inject] protected TabletApp Tablet { get; set; } = null!;
    [Inject] protected NavigationManager Navigation { get; set; } = null!;
    protected bool Ready { get; private set; }
    private DateOnly? availabilityAsOf;

    protected string? AvailabilityText(Orderability? status, bool captured = false) =>
        TabletAvailability.Label(status, availabilityAsOf, captured);

    protected RenderFragment? Availability(Orderability? status, bool captured = false)
    {
        if (AvailabilityText(status, captured) is not { } text) return null;
        return builder =>
        {
            builder.OpenElement(0, "span");
            builder.AddAttribute(1, "class", "availability-label");
            builder.AddMarkupContent(2, "<span aria-hidden=\"true\">ⓧ</span> ");
            builder.AddContent(3, text);
            builder.CloseElement();
        };
    }
    private int load;

    protected override void OnInitialized() { Tablet.Resumed += OnResumed; Tablet.PriceDayChanged += OnResumed; }
    protected override Task OnParametersSetAsync() => RefreshAsync();

    protected async Task RefreshAsync()
    {
        int current = ++load;
        long version = Tablet.SessionVersion;
        Ready = false;
        Clear();
        StateHasChanged();
        TabletEntry entry = await Tablet.EnterAsync();
        if (current != load || version != Tablet.SessionVersion) return;
        if (entry.Screen != EntryScreen.Home) { Navigation.NavigateTo("/"); return; }
        availabilityAsOf = entry.AvailabilityAsOf;
        await ReadAsync(entry.RepSubject!, () => current == load && version == Tablet.SessionVersion);
        if (current == load && version == Tablet.SessionVersion) Ready = true;
    }

    protected abstract void Clear();
    protected abstract Task ReadAsync(string rep, Func<bool> isCurrent);
    private void OnResumed() => _ = InvokeAsync(async () => { await RefreshAsync(); StateHasChanged(); });
    public void Dispose() { ++load; Tablet.Resumed -= OnResumed; Tablet.PriceDayChanged -= OnResumed; }
}
