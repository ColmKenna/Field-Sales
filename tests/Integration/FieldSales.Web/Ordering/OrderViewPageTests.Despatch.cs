using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Web.Tests;

/// <summary>WI-072 (T-7.3.1) despatch recording on the pages: H-03 pre-filled at each line's outstanding quantity with today's
/// date (H3.1), what has been sent in its own column (H3.2), and H-02's lines with what was sent and what is outstanding,
/// against scripted API replies (HO-US-004 S1–S4).</summary>
public sealed partial class OrderViewPageTests
{
    private static readonly Guid Kellys = Guid.Parse("00000000-0000-0000-0000-000000000005");
    private static readonly Guid Lynchs = Guid.Parse("00000000-0000-0000-0000-000000000006");
    private static readonly Guid Morans = Guid.Parse("00000000-0000-0000-0000-000000000007");
    private static readonly DateOnly Oct12 = new(2026, 10, 12);
    private static readonly DateOnly Oct19 = new(2026, 10, 19);
    private static readonly Guid[] KellysLines = [.. Enumerable.Range(1, 6).Select(n => Guid.Parse($"00000000-0000-0000-0005-00000000000{n}"))];

    [Fact] // S1
    public async Task Should_PreFillEveryLineAtItsOutstandingWithTodaysDate_When_RecordDespatchOpens()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string main = Between(await PageAsync(browser, $"/HeadOffice/Orders/{Kellys}/Despatch"), "<main", "</main>");

        Assert.Contains("Despatch recording", main);
        Assert.Matches("name=\"DespatchedOn\"[^>]*value=\"2026-10-12\"|value=\"2026-10-12\"[^>]*name=\"DespatchedOn\"", main);
        decimal[] outstanding = [36, 12, 24, 6, 48, 10];
        for (int index = 0; index < 6; index++)
        {
            Assert.Contains($"value=\"{KellysLines[index]}\"", main);
            Assert.Matches($"name=\"Lines\\[{index}\\]\\.Quantity\"[^>]*value=\"{outstanding[index]}\"|value=\"{outstanding[index]}\"[^>]*name=\"Lines\\[{index}\\]\\.Quantity\"", main);
        }
        Assert.Equal(6, Count(main, "data-sending-now"));

        using HttpResponseMessage recorded = await PostAsync(browser, $"/HeadOffice/Orders/{Kellys}/Despatch", main, DespatchFields(Oct12, outstanding));

        Assert.Equal(HttpStatusCode.Redirect, recorded.StatusCode);
        Assert.Equal($"/HeadOffice/Orders/{Kellys}", recorded.Headers.Location!.OriginalString);
        (Guid order, DespatchRequest sent) = Assert.Single(api.Despatches);
        Assert.Equal((Kellys, (DateOnly?)Oct12), (order, sent.DespatchedOn));
        Assert.Equal(KellysLines.Zip(outstanding).Select(pair => new DespatchRequestLine(pair.First, pair.Second)), sent.Lines!);
        Assert.Contains("<p role=\"status\">Despatch recorded.</p>", await PageAsync(browser, $"/HeadOffice/Orders/{Kellys}"));
    }

    [Fact] // S2 and S3 on H-02
    public async Task Should_ShowSentAndOutstandingWithPartlySent_When_TheRecordIsOpenedAfterAPartDespatch()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string partly = Between(await PageAsync(browser, $"/HeadOffice/Orders/{Kellys}"), "<main", "</main>");
        string all = Between(await PageAsync(browser, $"/HeadOffice/Orders/{Lynchs}"), "<main", "</main>");

        Assert.Contains("<p data-order-status>Accepted — partly sent</p>", partly);
        Assert.Contains("<th scope=\"col\">Despatched</th>", partly);
        Assert.Contains("<td data-line-despatched>24 sent 12 Oct, 12 outstanding</td>", Between(partly, "data-line=\"SUN-30\"", "</tr>"));
        Assert.Contains("<td data-line-despatched>12 sent 12 Oct</td>", Between(partly, "data-line=\"AFTER-200\"", "</tr>"));
        Assert.Contains("<p data-order-status>Accepted — all sent</p>", all);
        Assert.Contains("<td data-line-despatched>24 sent 12 Oct · 12 sent 19 Oct</td>", all);
    }

    [Fact] // S4: the refusal is shown against its line with what was typed
    public async Task Should_KeepTheEntriesAndShowOnlyNOutstanding_When_TheApiRefusesALine()
    {
        using OrderReplyHandler api = new() { DespatchRefusal = new() { [KellysLines[0].ToString()] = ["Only 36 outstanding"] } };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);
        string form = await PageAsync(browser, $"/HeadOffice/Orders/{Kellys}/Despatch");

        using HttpResponseMessage refused = await PostAsync(browser, $"/HeadOffice/Orders/{Kellys}/Despatch", form,
            DespatchFields(Oct12, [40, 12, 24, 6, 48, 10]));

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        string row = Between(WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()), "data-despatch-line=\"P-1\"", "</tr>");
        Assert.Contains("Only 36 outstanding", row);
        Assert.Matches("value=\"40\"", row);
        // WCAG 2.2 SC 3.3.1, 4.1.2: the refused input is marked invalid and points at the message beside it.
        Match input = Regex.Match(row, "<input[^>]*data-sending-now[^>]*>");
        Assert.Contains("aria-invalid=\"true\"", input.Value);
        string messageId = Regex.Match(input.Value, "aria-describedby=\"(?<id>[^\"]+)\"").Groups["id"].Value;
        Assert.Equal("Lines_0__Quantity-error", messageId);
        Assert.Matches($"<span[^>]*id=\"{messageId}\"[^>]*>Only 36 outstanding</span>", row);

        api.DespatchRefusal = null;
        api.DespatchConflict = true;
        using HttpResponseMessage moved = await PostAsync(browser, $"/HeadOffice/Orders/{Kellys}/Despatch", form,
            DespatchFields(Oct12, [36, 12, 24, 6, 48, 10]));
        Assert.Equal(HttpStatusCode.Redirect, moved.StatusCode);
        Assert.Contains("The order changed before the despatch could be recorded; this is it as it is now.",
            await PageAsync(browser, $"/HeadOffice/Orders/{Kellys}/Despatch"));
    }

    [Fact]
    public async Task Should_OfferRecordDespatchOnlyWhileSomethingIsOutstanding_When_TheRecordIsOpened()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string partly = await PageAsync(browser, $"/HeadOffice/Orders/{Kellys}");

        Assert.Contains($"<a class=\"button\" data-record-despatch href=\"/HeadOffice/Orders/{Kellys}/Despatch\">Record despatch...</a>", partly);
        Assert.DoesNotContain("data-record-despatch", await PageAsync(browser, $"/HeadOffice/Orders/{Lynchs}"));
        Assert.DoesNotContain("data-record-despatch", await PageAsync(browser, $"/HeadOffice/Orders/{Byrnes}"));
        Assert.Contains("Everything on this order has been sent.", await PageAsync(browser, $"/HeadOffice/Orders/{Lynchs}/Despatch"));
    }

    [Fact] // H3.2
    public async Task Should_ShowFullySentLinesWithoutAnInput_When_RecordDespatchOpens()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string main = Between(await PageAsync(browser, $"/HeadOffice/Orders/{Morans}/Despatch"), "<main", "</main>");

        string sent = Between(main, "data-despatch-line=\"SUN-30\"", "</tr>");
        Assert.Contains("<span class=\"despatch-history\">24 sent 12 Oct</span>", sent);
        Assert.Contains("<span class=\"despatch-history\">12 sent 19 Oct</span>", sent);
        Assert.DoesNotContain("<input", sent);
        string open = Between(main, "data-despatch-line=\"AFTER-200\"", "</tr>");
        Assert.Matches("name=\"Lines\\[0\\]\\.Quantity\"[^>]*value=\"6\"|value=\"6\"[^>]*name=\"Lines\\[0\\]\\.Quantity\"", open);
        Assert.Equal(1, Count(main, "data-sending-now"));
    }

    private static Dictionary<string, string> DespatchFields(DateOnly on, decimal[] quantities)
    {
        Dictionary<string, string> fields = new() { ["DespatchedOn"] = on.ToString("yyyy-MM-dd") };
        for (int index = 0; index < quantities.Length; index++)
        {
            fields[$"Lines[{index}].LineId"] = KellysLines[index].ToString();
            fields[$"Lines[{index}].Quantity"] = quantities[index].ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return fields;
    }

    private sealed partial class OrderReplyHandler
    {
        public Dictionary<string, string[]>? DespatchRefusal { get; set; }
        public bool DespatchConflict { get; set; }
        public List<(Guid Order, DespatchRequest Despatch)> Despatches { get; } = [];

        private static DespatchForm KellysForm => new(Kellys, "O-00000000", "Kelly's, Wicklow", OrderViewContract.Accepted,
            OrderViewContract.NotSent, Oct12, new DateOnly(2026, 10, 1),
            [.. new[] { 36m, 12m, 24m, 6m, 48m, 10m }.Select((quantity, index) => new DespatchFormLine(KellysLines[index], $"P-{index + 1}",
                $"Product {index + 1}", quantity, "Each", [], quantity))]);

        private static DespatchForm LynchsForm => new(Lynchs, "O-00000000", "Lynch's, Bray", OrderViewContract.Accepted,
            OrderViewContract.AllSent, Oct19, new DateOnly(2026, 10, 1),
            [new DespatchFormLine(Guid.NewGuid(), "SUN-30", "SPF30 Sun Lotion 200ml", 36m, "Each", [new(Oct12, 24), new(Oct19, 12)], 0m)]);

        private static DespatchForm MoransForm => new(Morans, "O-00000000", "Moran's, Bray", OrderViewContract.Accepted,
            OrderViewContract.PartlySent, Oct19, new DateOnly(2026, 10, 1),
            [
                new DespatchFormLine(Guid.NewGuid(), "SUN-30", "SPF30 Sun Lotion 200ml", 36m, "Each", [new(Oct12, 24), new(Oct19, 12)], 0m),
                new DespatchFormLine(Guid.NewGuid(), "AFTER-200", "Aftersun Gel 200ml", 6m, "Each", [], 6m)
            ]);

        private static OrderRecord KellysRecord => Accepted(Kellys, OrderViewContract.PartlySent, [OrderViewContract.Despatch],
            new OrderRecordLine("SUN-30", "SPF30 Sun Lotion 200ml", 36m, "Each", 20m, "Base price", 720m, [new(Oct12, 24)], 12m),
            new OrderRecordLine("AFTER-200", "Aftersun Gel 200ml", 12m, "Each", 5m, "Base price", 60m, [new(Oct12, 12)], 0m));

        private static OrderRecord LynchsRecord => Accepted(Lynchs, OrderViewContract.AllSent, [],
            new OrderRecordLine("SUN-30", "SPF30 Sun Lotion 200ml", 36m, "Each", 20m, "Base price", 720m, [new(Oct12, 24), new(Oct19, 12)], 0m));

        private static OrderRecord Accepted(Guid id, string fulfilment, IReadOnlyList<string> actions, params OrderRecordLine[] lines) =>
            new(id, "O-00000000", "Kelly's, Wicklow", "Colm Kenna", Day, FourPm.AddHours(-3), OrderViewContract.Accepted, FourPm, FourPm, [],
                lines, lines.Sum(line => line.Amount), lines.Sum(line => line.Amount), Actions: actions, Fulfilment: fulfilment);

        private async Task<HttpResponseMessage?> DespatchReplyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get)
            {
                object? reply = path == OrderViewContract.OrderPath(Kellys) ? KellysRecord
                    : path == OrderViewContract.OrderPath(Lynchs) ? LynchsRecord
                    : path == OrderViewContract.DespatchFormPath(Kellys) ? KellysForm
                    : path == OrderViewContract.DespatchFormPath(Lynchs) ? LynchsForm
                    : path == OrderViewContract.DespatchFormPath(Morans) ? MoransForm
                    : null;
                return reply is null ? null : new(HttpStatusCode.OK) { Content = JsonContent.Create(reply, reply.GetType()) };
            }
            if (request.Method != HttpMethod.Post || path != OrderViewContract.DespatchesPath(Kellys)) return null;
            Despatches.Add((Kellys, (await request.Content!.ReadFromJsonAsync<DespatchRequest>(cancellationToken))!));
            if (DespatchRefusal is not null)
                return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new ProductValidationErrors(DespatchRefusal)) };
            return DespatchConflict ? new(HttpStatusCode.Conflict) : new(HttpStatusCode.NoContent);
        }
    }
}
