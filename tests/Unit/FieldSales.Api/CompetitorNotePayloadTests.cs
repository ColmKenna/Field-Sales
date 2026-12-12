using System.Text;
using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Calls.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Api.Tests;

/// <summary>WI-057 agreed scenario 14 (T-5.8.1 D8): the server's structure check on a Call's Competitor Notes, without the database.
/// Storing the notes is scenario 15, end to end.</summary>
[Trait("Category", "Unit")]
public sealed class CompetitorNotePayloadTests
{
    private static readonly Guid Shop = new("3c0f6a52-0000-0000-0000-000000000001");
    private static readonly CompetitorLinkedProduct Spf30 = new(new("6b2a9e11-0000-0000-0000-000000000001"), "SPF30-200", "SPF30 Sun Lotion 200ml");
    private static readonly CompetitorLinkedGroup Suncare = new(new("6b2a9e11-0000-0000-0000-0000000000c1"), "Suncare");

    private static TabletCall Call(Guid id, params CallCompetitorNote[] notes) => new(CallContract.Schema, CallContract.CurrentVersion, id,
        Shop, "colm", new DateOnly(2026, 9, 22), new DateTimeOffset(2026, 9, 22, 9, 15, 0, TimeSpan.FromHours(1)), CallChannel.InPerson,
        new("1.5", new DateTimeOffset(2026, 9, 22, 6, 30, 0, TimeSpan.Zero)), CompetitorNotes: notes);

    private static CallCompetitorNote Note(CompetitorLinkType linkTo = CompetitorLinkType.None, string text = "Competitor 250ml SPF30 on shelf",
        IReadOnlyList<CompetitorLinkedProduct>? products = null, CompetitorLinkedGroup? range = null, CompetitorLinkedGroup? category = null) =>
        new(Guid.NewGuid(), text, linkTo, products, range, category);

    [Theory]
    [InlineData("blank text", UploadFaults.Incomplete)]
    [InlineData("text too long", UploadFaults.Incomplete)]
    [InlineData("unknown link type", UploadFaults.Corrupt)]
    [InlineData("products with none", UploadFaults.Incomplete)]
    [InlineData("a product twice", UploadFaults.Incomplete)]
    [InlineData("a product with no id", UploadFaults.Incomplete)]
    [InlineData("none carrying a category", UploadFaults.Incomplete)]
    [InlineData("category carrying products", UploadFaults.Incomplete)]
    [InlineData("range with no id", UploadFaults.Incomplete)]
    [InlineData("the same note twice", UploadFaults.Incomplete)]
    public void Should_RefuseTheCall_When_ACompetitorNoteIsMalformed(string fault, string expected)
    {
        Guid id = Guid.NewGuid();
        CallCompetitorNote twice = Note();
        string body = fault switch
        {
            "blank text" => Json(Call(id, Note(text: " "))),
            "text too long" => Json(Call(id, Note(text: new string('x', CallCompetitorNote.MaximumTextLength + 1)))),
            "unknown link type" => Json(Call(id, Note())).Replace("\"linkTo\":\"None\"", "\"linkTo\":\"Supplier\"", StringComparison.Ordinal),
            "products with none" => Json(Call(id, Note(CompetitorLinkType.Products, products: []))),
            "a product twice" => Json(Call(id, Note(CompetitorLinkType.Products, products: [Spf30, Spf30]))),
            "a product with no id" => Json(Call(id, Note(CompetitorLinkType.Products, products: [Spf30 with { ProductId = Guid.Empty }]))),
            "none carrying a category" => Json(Call(id, Note(category: Suncare))),
            "category carrying products" => Json(Call(id, Note(CompetitorLinkType.Category, products: [Spf30], category: Suncare))),
            "range with no id" => Json(Call(id, Note(CompetitorLinkType.Range, range: new(Guid.Empty, "Autumn")))),
            "the same note twice" => Json(Call(id, twice, twice with { Text = "Rival stand" })),
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };

        TabletCall? read = TabletWorkReceiver.ReadCall(id, Encoding.UTF8.GetBytes(body), out ReceiveResult? refused);

        Assert.Null(read);
        Assert.Equal((ReceiveOutcome.Refused, expected), (refused!.Outcome, refused.Fault));
    }

    [Fact]
    public void Should_AcceptTheCall_When_CompetitorNotesCoverAllLinkTypes()
    {
        Guid id = Guid.NewGuid();
        TabletCall call = Call(
            id,
            Note(),
            Note(CompetitorLinkType.Products, products: [Spf30]),
            Note(CompetitorLinkType.Category, category: Suncare),
            Note(CompetitorLinkType.Range, range: new(Guid.NewGuid(), "Autumn")));

        TabletCall? read = TabletWorkReceiver.ReadCall(id, Encoding.UTF8.GetBytes(Json(call)), out ReceiveResult? result);

        Assert.NotNull(read);
        Assert.Null(result);
    }

    [Theory]
    [InlineData("none-valid", true)]
    [InlineData("products-valid", true)]
    [InlineData("range-valid", true)]
    [InlineData("category-valid", true)]
    [InlineData("empty-id", false)]
    [InlineData("null-text", false)]
    [InlineData("none-with-products", false)]
    [InlineData("none-with-range", false)]
    [InlineData("none-with-category", false)]
    [InlineData("products-null", false)]
    [InlineData("products-empty", false)]
    [InlineData("products-with-range", false)]
    [InlineData("products-with-category", false)]
    [InlineData("products-null-item", false)]
    [InlineData("products-empty-id", false)]
    [InlineData("products-blank-code", false)]
    [InlineData("products-blank-name", false)]
    [InlineData("products-duplicate", false)]
    [InlineData("range-null", false)]
    [InlineData("range-empty-id", false)]
    [InlineData("range-blank-name", false)]
    [InlineData("range-with-products", false)]
    [InlineData("range-with-category", false)]
    [InlineData("category-null", false)]
    [InlineData("category-empty-id", false)]
    [InlineData("category-blank-name", false)]
    [InlineData("category-with-products", false)]
    [InlineData("category-with-range", false)]
    [InlineData("unknown-link-type", false)]
    public void Should_ValidateStructure_When_CheckingCompetitorNoteIsWellFormed(string kind, bool expected)
    {
        CompetitorLinkedGroup autumn = new(new("6b2a9e11-0000-0000-0000-0000000000a1"), "Autumn");
        CallCompetitorNote note = kind switch
        {
            "none-valid" => Note(),
            "products-valid" => Note(CompetitorLinkType.Products, products: [Spf30]),
            "range-valid" => Note(CompetitorLinkType.Range, range: autumn),
            "category-valid" => Note(CompetitorLinkType.Category, category: Suncare),
            "empty-id" => Note() with { Id = Guid.Empty },
            "null-text" => Note(text: null!),
            "none-with-products" => Note(products: [Spf30]),
            "none-with-range" => Note(range: autumn),
            "none-with-category" => Note(category: Suncare),
            "products-null" => Note(CompetitorLinkType.Products),
            "products-empty" => Note(CompetitorLinkType.Products, products: []),
            "products-with-range" => Note(CompetitorLinkType.Products, products: [Spf30], range: autumn),
            "products-with-category" => Note(CompetitorLinkType.Products, products: [Spf30], category: Suncare),
            "products-null-item" => Note(CompetitorLinkType.Products, products: [null!]),
            "products-empty-id" => Note(CompetitorLinkType.Products, products: [Spf30 with { ProductId = Guid.Empty }]),
            "products-blank-code" => Note(CompetitorLinkType.Products, products: [Spf30 with { ProductCode = " " }]),
            "products-blank-name" => Note(CompetitorLinkType.Products, products: [Spf30 with { ProductName = " " }]),
            "products-duplicate" => Note(CompetitorLinkType.Products, products: [Spf30, Spf30]),
            "range-null" => Note(CompetitorLinkType.Range),
            "range-empty-id" => Note(CompetitorLinkType.Range, range: autumn with { Id = Guid.Empty }),
            "range-blank-name" => Note(CompetitorLinkType.Range, range: autumn with { Name = " " }),
            "range-with-products" => Note(CompetitorLinkType.Range, products: [Spf30], range: autumn),
            "range-with-category" => Note(CompetitorLinkType.Range, range: autumn, category: Suncare),
            "category-null" => Note(CompetitorLinkType.Category),
            "category-empty-id" => Note(CompetitorLinkType.Category, category: Suncare with { Id = Guid.Empty }),
            "category-blank-name" => Note(CompetitorLinkType.Category, category: Suncare with { Name = " " }),
            "category-with-products" => Note(CompetitorLinkType.Category, products: [Spf30], category: Suncare),
            "category-with-range" => Note(CompetitorLinkType.Category, range: autumn, category: Suncare),
            "unknown-link-type" => Note((CompetitorLinkType)999),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        Assert.Equal(expected, note.IsWellFormed);
    }

    private static string Json(TabletCall call) => JsonSerializer.Serialize(call, CallJsonContext.Default.TabletCall);
}
