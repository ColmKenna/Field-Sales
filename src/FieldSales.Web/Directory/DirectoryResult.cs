using System.Net;
using FieldSales.Directory.Contracts;
using FieldSales.Web.Security;
using Microsoft.AspNetCore.Mvc;

namespace FieldSales.Web.Directory;

/// <summary>A Directory or Coverage API reply: a usable value, or the failure's status. A refusal also carries the API's
/// message and the field it is about.</summary>
public sealed record DirectoryResult<T>(HttpStatusCode Status, T? Value = default, string? Error = null,
    string? Field = null, bool RequiresDuplicateConfirmation = false, MainContactConfirmation? Confirmation = null)
{
    public bool Success => (int)Status is >= 200 and < 300 && Value is not null;
    public bool IsRefusal => StaffApiTransport.IsRefusal(Status);

    /// <summary>The page's answer when the read or change did not succeed, matching the catalogue pages: a missing record
    /// is 404, a rejected token signs in again, a refusal of access goes to the access-denied flow, and a refusal of the
    /// request (400 or 409) keeps its status. Anything else, including an API fault or a reply the page cannot use,
    /// is 503.</summary>
    public IActionResult FailureResult() => Status switch
    {
        HttpStatusCode.NotFound => new NotFoundResult(),
        HttpStatusCode.Unauthorized => new ChallengeResult(),
        HttpStatusCode.Forbidden => new ForbidResult(),
        HttpStatusCode.BadRequest or HttpStatusCode.Conflict => new StatusCodeResult((int)Status),
        _ => new StatusCodeResult(StatusCodes.Status503ServiceUnavailable)
    };
}
