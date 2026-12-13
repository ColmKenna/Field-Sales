using System.Net;
using System.Net.Http.Json;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Web.Tests;

/// <summary>WI-080 (T-8.4.1) agreed scenario 14: H-02 shows a line removed at acceptance as not supplied, with its reason and no
/// price or amount, beside the note naming the rep and both totals (D6, D7). H-03 says nothing is left to send when every line was
/// removed (D2). Against scripted API replies; what the API returns is covered by OrderViewApiTests.</summary>
public sealed partial class OrderViewPageTests
{
    private static readonly Guid Dunnes = Guid.Parse("00000000-0000-0000-0000-000000000009");
    private static readonly Guid Foleys = Guid.Parse("00000000-0000-0000-0000-00000000000a");

    [Fact] // 14
    public async Task Should_ShowTheRemovedLineAsNotSuppliedWithTheNoteAndBothTotals_When_ALineWasRemoved()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string main = Between(await PageAsync(browser, $"/HeadOffice/Orders/{Dunnes}"), "<main", "</main>");

        string removed = Between(main, "data-line=\"WIPE-64\"", "</tr>");
        Assert.Contains("Nappy Wipes 64pk", removed);
        Assert.Contains("Not supplied — no longer available. Removed automatically.", removed);
        Assert.DoesNotContain("€", removed);
        Assert.DoesNotContain("Base price", removed);
        Assert.DoesNotContain("data-line-despatched", removed);
        Assert.Contains("<td data-line-despatched>36 outstanding</td>", Between(main, "data-line=\"SUN-30\"", "</tr>"));
        Assert.Contains("<li>1 line could not be supplied and was removed — Colm Kenna prompted to tell the customer</li>",
            Between(main, "id=\"notes-heading\"", "</section>"));
        Assert.Contains("<dd data-total-captured>€921.60</dd>", main);
        Assert.Contains("<dd data-total-accepted>€720.00</dd>", main);
    }

    [Fact] // D2 on H-03
    public async Task Should_SayNothingIsLeftToSend_When_EveryLineWasRemoved()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string main = Between(await PageAsync(browser, $"/HeadOffice/Orders/{Foleys}/Despatch"), "<main", "</main>");

        Assert.Contains("<p data-despatch-closed>Nothing is left to send: every line on this order was removed when it was accepted.</p>", main);
        Assert.DoesNotContain("Everything on this order has been sent.", main);
        Assert.DoesNotContain("type=\"date\"", main);
    }

    private sealed partial class OrderReplyHandler
    {
        private static OrderRecord DunnesRecord => new(Dunnes, "O-00000000", "Dunne's Pharmacy, Bray", "Colm Kenna", Day,
            FourPm.AddHours(-3), OrderViewContract.Accepted, FourPm, FourPm,
            ["1 line could not be supplied and was removed — Colm Kenna prompted to tell the customer"],
            [
                new OrderRecordLine("SUN-30", "SPF30 Sun Lotion 200ml", 36m, "Each", 20m, "Base price", 720m, [], 36m),
                new OrderRecordLine("WIPE-64", "Nappy Wipes 64pk", 96m, "Each", 2.10m, "Base price", 201.60m,
                    RemovedReason: "no longer available")
            ], 921.60m, 720m, Actions: [OrderViewContract.Despatch], Fulfilment: OrderViewContract.NotSent);

        private static DespatchForm FoleysForm => new(Foleys, "O-00000000", "Foley's, Arklow", OrderViewContract.Accepted,
            OrderViewContract.NotSent, Day, Day, []);

        private static HttpResponseMessage? RemovedLinesReply(HttpRequestMessage request)
        {
            if (request.Method != HttpMethod.Get) return null;
            string path = request.RequestUri!.AbsolutePath;
            object? reply = path == OrderViewContract.OrderPath(Dunnes) ? DunnesRecord
                : path == OrderViewContract.DespatchFormPath(Foleys) ? FoleysForm
                : null;
            return reply is null ? null : new(HttpStatusCode.OK) { Content = JsonContent.Create(reply, reply.GetType()) };
        }
    }
}
