namespace FieldSales.Web.Security;

/// <summary>The names the sign-in saves the identity host's tokens under in the session (ASP.NET Core's SaveTokens names). The
/// first two are also the token endpoint's reply fields.</summary>
internal static class StaffTokenNames
{
    public const string AccessToken = "access_token";
    public const string RefreshToken = "refresh_token";
    public const string ExpiresAt = "expires_at";
}
