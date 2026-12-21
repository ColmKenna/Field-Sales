using FieldSales.ReferenceData;

namespace FieldSales.Web.ReferenceData;

/// <summary>Validates <see cref="FieldSales.ReferenceData"/> API replies shared between the Catalogue and Directory clients.</summary>
internal static class ReferenceDataReplyValidator
{
    public static bool ValidReferenceList(ReferenceListViewModel list, bool requireVersion = false) =>
        list.SelectedList is not null && list.AvailableLists is not null
        && list.Items is not null && list.Items.All(item => item is not null && ValidReferenceItem(item, requireVersion));

    public static bool ValidReferenceItem(ReferenceListItem item, bool requireVersion = false) =>
        item.Name is not null && item.Usage is not null && (!requireVersion || item.Version is not null);
}
