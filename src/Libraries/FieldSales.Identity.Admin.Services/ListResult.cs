using System.Diagnostics.CodeAnalysis;

namespace FieldSales.Identity.Services;

/// <summary>
///     A generic single page of <typeparamref name="T" /> results, along with enough
///     information for the caller to render pagination controls.
/// </summary>
public sealed class ListResult<T>
{
    public required IReadOnlyList<T> Items { get; init; }

    public required int TotalCount { get; init; }

    public required int PageNumber { get; init; }

    public required int PageSize { get; init; }

    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));

    public bool HasPreviousPage => PageNumber > 1;

    public bool HasNextPage => PageNumber < TotalPages;

    [SuppressMessage("Design", "CA1000:Do not declare static members on generic types",
        Justification = "Static factory methods on ListResult<T> are part of the established public contract.")]
    public static ListResult<T> Page(IReadOnlyList<T> items, int totalCount, Pagination pagination)
    {
        Pagination normalized = pagination.Normalize();
        return new()
        {
            Items = items, TotalCount = totalCount,
            PageNumber = normalized.PageNumber, PageSize = normalized.PageSize
        };
    }

    [SuppressMessage("Design", "CA1000:Do not declare static members on generic types",
        Justification = "Static factory methods on ListResult<T> are part of the established public contract.")]
    public static ListResult<T> Empty(Pagination pagination) => Page(Array.Empty<T>(), 0, pagination);

    [SuppressMessage("Design", "CA1000:Do not declare static members on generic types",
        Justification = "Static factory methods on ListResult<T> are part of the established public contract.")]
    public static ListResult<T> Empty(int pageNumber = 1, int pageSize = 10) =>
        Empty(Pagination.Normalize(pageNumber, pageSize));
}