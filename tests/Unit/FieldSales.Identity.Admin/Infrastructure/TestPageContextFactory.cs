using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Infrastructure;

/// <summary>Creates Razor <see cref="PageContext"/> and <see cref="TempDataDictionary"/> fixtures for Admin page model tests.</summary>
internal static class TestPageContextFactory
{
    public static (PageContext PageContext, TempDataDictionary TempData) Create(ClaimsPrincipal? user = null)
    {
        var httpContext = new DefaultHttpContext();
        if (user is not null)
        {
            httpContext.User = user;
        }

        var modelState = new ModelStateDictionary();
        var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor(), modelState);
        var pageContext = new PageContext(actionContext)
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), modelState)
        };
        var tempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
        return (pageContext, tempData);
    }

    public static (PageContext PageContext, TempDataDictionary TempData) CreateWithUser(string? userId)
    {
        var identity = new ClaimsIdentity(
            userId is null ? [] : [new Claim(ClaimTypes.NameIdentifier, userId)],
            "test");
        return Create(new ClaimsPrincipal(identity));
    }

    public static void ApplyTo(PageModel model, ClaimsPrincipal? user = null)
    {
        (PageContext pageContext, TempDataDictionary tempData) = Create(user);
        model.PageContext = pageContext;
        model.TempData = tempData;
    }
}
