using Microsoft.AspNetCore.Mvc.Filters;

namespace Kash.Api.Filters;

/// <summary>
/// Acota page/pageSize en todos los endpoints paginados: sin esto, pageSize=1000000 devuelve la tabla entera
/// y un valor negativo acaba en un OFFSET negativo (error SQL). El máximo coincide con lo que pide el frontend.
/// </summary>
public sealed class PaginacionFilter : IActionFilter
{
    public const int MaxPageSize = 1000;

    public void OnActionExecuting(ActionExecutingContext context)
    {
        var args = context.ActionArguments;
        if (args.TryGetValue("page", out var page) && page is int p) args["page"] = Math.Max(1, p);
        if (args.TryGetValue("pageSize", out var size) && size is int s) args["pageSize"] = Math.Clamp(s, 1, MaxPageSize);
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}
