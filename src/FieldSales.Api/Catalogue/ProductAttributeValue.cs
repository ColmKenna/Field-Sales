namespace FieldSales.Api.Catalogue;

/// <summary>One attribute on a product: a name from the Attribute names list, its value as entered, and its place in the product's list.</summary>
public sealed class ProductAttributeValue
{
    private ProductAttributeValue() { }
    internal ProductAttributeValue(Guid productId, AttributeName name, string value, int position)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (name.IsArchived) throw new ArgumentException("Archived attribute names cannot be selected for new references.", nameof(name));
        Id = Guid.NewGuid();
        ProductId = productId;
        AttributeNameId = name.Id;
        AttributeName = name;
        Value = value;
        Position = position;
    }
    public Guid Id { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid AttributeNameId { get; private set; }
    public AttributeName AttributeName { get; private set; } = null!;
    public string Value { get; private set; } = string.Empty;
    public int Position { get; private set; }
}
