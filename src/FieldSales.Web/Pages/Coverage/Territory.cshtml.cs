using FieldSales.Directory.Contracts;
using FieldSales.Web.Coverage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.Coverage;

public sealed class TerritoryModel(CoverageApiClient coverage) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? RepSubject { get; set; }
    [BindProperty(SupportsGet = true)] public string? Filter { get; set; }
    public IReadOnlyList<StaffChoice> Reps { get; private set; } = [];
    public RepTerritoryPage? Territory { get; private set; }
    public Dictionary<Guid, string[]> MatchingCounties { get; private set; } = [];
    public IReadOnlyList<RepTerritoryAssignment> VisibleAssignments { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (string.IsNullOrWhiteSpace(RepSubject))
        {
            var reps = await coverage.RepsAsync(HttpContext.RequestAborted);
            if (!reps.Success) return reps.FailureResult();
            Reps = reps.Value!; return Page();
        }
        var result = await coverage.TerritoryAsync(RepSubject, HttpContext.RequestAborted);
        if (!result.Success) return result.FailureResult();
        Territory = result.Value!;
        string search = Filter?.Trim() ?? "";
        bool Matches(string text) => text.Contains(search, StringComparison.OrdinalIgnoreCase);
        if (search.Length > 0)
        {
            MatchingCounties = Territory.Assignments
                .Where(row => row.Assignment.Assignment.Target.Level == TerritoryLevel.Region && row.Counties is { Count: > 0 })
                .ToDictionary(row => row.Assignment.Assignment.Id,
                    row => row.Counties!.Where(Matches).ToArray());
        }
        VisibleAssignments = Territory.Assignments.Select(row => Matches(row.Assignment.Name) || Matches(row.Context)
                ? row : row with { Towns = row.Towns.Where(town => Matches(town.Name)).ToArray() })
            .Where(row => Matches(row.Assignment.Name) || Matches(row.Context) || row.Towns.Count > 0
                || MatchingCounties.TryGetValue(row.Assignment.Assignment.Id, out var matches) && matches.Length > 0).ToArray();
        return Page();
    }
}
