using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.API;


/// <summary>
/// Simple API key authorization using X-API-KEY header and permission checks.
/// </summary>
public class ApiKeyAuthorizeAttribute : Attribute, IAsyncActionFilter
{
    private readonly string _requiredPermission;

    public const string HeaderName = "X-API-KEY";

    public ApiKeyAuthorizeAttribute(string requiredPermission)
    {
        _requiredPermission = requiredPermission;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var options = context.HttpContext.RequestServices.GetService(typeof(IOptions<ApiKeyOptions>)) as IOptions<ApiKeyOptions>;
        var config = options?.Value;

        if (config == null || config.Keys.Count == 0)
        {
            context.Result = new UnauthorizedObjectResult("API key configuration is missing");
            return;
        }

        if (!context.HttpContext.Request.Headers.TryGetValue(HeaderName, out var provided))
        {
            context.Result = new UnauthorizedObjectResult("Missing X-API-KEY header");
            return;
        }

        var key = provided.ToString();
        var entry = config.Keys.FirstOrDefault(k => k.Key == key);
        if (entry == null)
        {
            context.Result = new UnauthorizedObjectResult("Invalid API key");
            return;
        }

        if (!entry.Permissions.Any(p => string.Equals(p, _requiredPermission, StringComparison.OrdinalIgnoreCase)))
        {
            context.Result = new ForbidResult();
            return;
        }

        await next();
    }
}
