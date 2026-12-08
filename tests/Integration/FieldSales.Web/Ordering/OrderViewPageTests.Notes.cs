using System.Net;
using System.Net.Http.Json;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Web.Tests;

/// <summary>WI-073 (T-7.4.1): H-02 shows the notes recorded at acceptance as plain sentences, most consequential first (H2.7),
/// against a scripted API reply.</summary>
public sealed partial class OrderViewPageTests
{
    private static readonly Guid Walshs = Guid.Parse("00000000-0000-0000-0000-000000000008");

    [Fact]
    public async Task Should_ListEachNoteAsASentence_When_H02ShowsAnAnnotatedOrder()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string notes = Between(await PageAsync(browser, $"/HeadOffice/Orders/{Walshs}"), "id=\"notes-heading\"", "</section>");

        Assert.Contains("<li>Large — 3.2× target for October</li>", notes);
        Assert.Contains("<li>New location — 2nd order</li>", notes);
        Assert.True(notes.IndexOf("Large", StringComparison.Ordinal) < notes.IndexOf("New location", StringComparison.Ordinal));
        Assert.DoesNotContain("No notes on this order.", notes);
    }

    private sealed partial class OrderReplyHandler
    {
        private static OrderRecord AnnotatedRecord => new(Walshs, "O-00000000", "Walsh's Shop, Tinahely", "Colm Kenna", Day,
            FourPm.AddHours(-3), OrderViewContract.Accepted, FourPm, FourPm,
            ["Large — 3.2× target for October", "New location — 2nd order"],
            [new OrderRecordLine("SUN-30", "SPF30 Sun Lotion 200ml", 6m, "Each", 20m, "Base price", 120m)], 120m, 120m, Actions: []);

        private static HttpResponseMessage? NotesReply(HttpRequestMessage request) =>
            request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == OrderViewContract.OrderPath(Walshs)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(AnnotatedRecord) }
                : null;
    }
}
