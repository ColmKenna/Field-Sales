using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FieldSales.AccessibleForms;

/// <summary>
///     Tracks validation message IDs rendered inside a single <c>&lt;form&gt;</c> and the <c>aria-describedby</c>
///     error IDs injected by <see cref="InvalidFieldTagHelper"/>, so <see cref="AccessibleFormTagHelper"/> can strip
///     any injected reference whose target element was never rendered.
/// </summary>
internal sealed class FormErrorScope
{
    private static readonly object ScopeKey = new();

    private readonly HashSet<string> _renderedErrorIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _trackedDescribedByIds = new(StringComparer.Ordinal);

    public bool HasTrackedDescribedByIds => _trackedDescribedByIds.Count > 0;

    public void RegisterErrorId(string id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            _renderedErrorIds.Add(id);
        }
    }

    public void TrackDescribedBy(string id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            _trackedDescribedByIds.Add(id);
        }
    }

    public HashSet<string>? MissingErrorIds()
    {
        HashSet<string>? missing = null;
        foreach (string id in _trackedDescribedByIds)
        {
            if (!_renderedErrorIds.Contains(id))
            {
                missing ??= new HashSet<string>(StringComparer.Ordinal);
                missing.Add(id);
            }
        }

        return missing;
    }

    public static FormErrorScope? Current(ViewContext? viewContext, TagHelperContext? tagHelperContext)
    {
        if (viewContext?.HttpContext?.Items is { } httpItems &&
            httpItems.TryGetValue(ScopeKey, out object? fromHttp) &&
            fromHttp is FormErrorScope httpScope)
        {
            return httpScope;
        }

        if (tagHelperContext?.Items is { } tagItems &&
            tagItems.TryGetValue(ScopeKey, out object? fromTag) &&
            fromTag is FormErrorScope tagScope)
        {
            return tagScope;
        }

        return null;
    }

    public static ScopeHandle Push(ViewContext? viewContext, TagHelperContext? tagHelperContext, FormErrorScope scope)
    {
        IDictionary<object, object?>? httpItems = viewContext?.HttpContext?.Items;
        object? previousHttp = null;
        bool hadHttp = httpItems is not null && httpItems.TryGetValue(ScopeKey, out previousHttp);
        if (httpItems is not null)
        {
            httpItems[ScopeKey] = scope;
        }

        IDictionary<object, object>? tagItems = tagHelperContext?.Items;
        object? previousTag = null;
        bool hadTag = tagItems is not null && tagItems.TryGetValue(ScopeKey, out previousTag);
        if (tagItems is not null)
        {
            tagItems[ScopeKey] = scope;
        }

        return new ScopeHandle(httpItems, hadHttp, previousHttp, tagItems, hadTag, previousTag);
    }

    internal readonly struct ScopeHandle(
        IDictionary<object, object?>? httpItems,
        bool hadHttp,
        object? previousHttp,
        IDictionary<object, object>? tagItems,
        bool hadTag,
        object? previousTag) : IDisposable
    {
        public void Dispose()
        {
            if (httpItems is not null)
            {
                if (hadHttp) httpItems[ScopeKey] = previousHttp;
                else httpItems.Remove(ScopeKey);
            }

            if (tagItems is not null)
            {
                if (hadTag && previousTag is not null) tagItems[ScopeKey] = previousTag;
                else tagItems.Remove(ScopeKey);
            }
        }
    }
}
