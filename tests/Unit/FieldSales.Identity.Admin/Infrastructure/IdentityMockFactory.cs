using FieldSales.Identity.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Infrastructure;

/// <summary>Creates standard ASP.NET Core Identity manager mocks for unit tests.</summary>
internal static class IdentityMockFactory
{
    public static Mock<UserManager<ApplicationUser>> CreateUserManager() => new(
        Mock.Of<IUserStore<ApplicationUser>>(),
        null!, null!, null!, null!, null!, null!, null!, null!);

    public static Mock<RoleManager<IdentityRole>> CreateRoleManager() => new(
        Mock.Of<IRoleStore<IdentityRole>>(),
        null!, null!, null!, null!);

    public static Mock<SignInManager<ApplicationUser>> CreateSignInManager(
        UserManager<ApplicationUser>? userManager = null) => new(
        userManager ?? CreateUserManager().Object,
        Mock.Of<IHttpContextAccessor>(),
        Mock.Of<IUserClaimsPrincipalFactory<ApplicationUser>>(),
        null!, null!, null!, null!);
}
