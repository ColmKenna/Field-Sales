using System.Net;
using FieldSales.Directory.Contracts;
using FieldSales.Web.Security;

namespace FieldSales.Web.Directory;

/// <summary>A Directory or Coverage API reply: a usable value, or the failure's status. A refusal also carries the API's
/// message and the field it is about.</summary>
public sealed record DirectoryResult<T>(HttpStatusCode Status, T? Value = default, string? Error = null,
    string? Field = null, bool RequiresDuplicateConfirmation = false, MainContactConfirmation? Confirmation = null)
{
    public bool Success => (int)Status is >= 200 and < 300 && Value is not null;
    public bool IsRefusal => StaffApiTransport.IsRefusal(Status);
}
