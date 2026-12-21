namespace FieldSales.Web.Catalogue;

public enum CatalogueSaveStatus { Saved, Invalid, Missing, Unavailable }

public sealed record CatalogueSaveResult(CatalogueSaveStatus Status,
    IReadOnlyDictionary<string, string[]>? Errors = null, Guid? Id = null)
{
    public string? FirstError => Errors?.Values.SelectMany(messages => messages).FirstOrDefault();
}
