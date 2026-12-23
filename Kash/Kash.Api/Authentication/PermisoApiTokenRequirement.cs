using System.Security.Claims;
using Kash.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;

namespace Kash.Api.Authentication;

/// <summary>
/// Abre una acción que escribe a los tokens con permiso para crear gastos. Cualquier otra escritura
/// queda denegada a los tokens limitados.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PermiteTokenDeGastosAttribute : Attribute;

/// <summary>
/// Aplica el permiso del token de API. Va en la política por defecto, así que vale para todo <c>[Authorize]</c>
/// sin política ni roles. La sesión normal siempre lo cumple.
/// Un token limitado puede hacer cualquier <c>GET</c>: por eso un <c>GET</c> nunca debe cambiar datos del usuario.
/// </summary>
public sealed class PermisoApiTokenRequirement : AuthorizationHandler<PermisoApiTokenRequirement>, IAuthorizationRequirement
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermisoApiTokenRequirement requirement)
    {
        if (Permitido(context.User, context.Resource as HttpContext)) context.Succeed(requirement);
        return Task.CompletedTask;
    }

    private static bool Permitido(ClaimsPrincipal usuario, HttpContext? http)
    {
        if (!usuario.EsTokenLimitado()) return true;
        if (http is null) return false;

        var esConsulta = HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method);
        return usuario.FindFirstValue(ApiTokenAuthenticationHandler.ClaimPermiso) switch
        {
            PermisoApiToken.Lectura => esConsulta,
            PermisoApiToken.Gastos => esConsulta || http.GetEndpoint()?.Metadata.GetMetadata<PermiteTokenDeGastosAttribute>() is not null,
            _ => false
        };
    }
}

public static class ApiTokenPrincipalExtensions
{
    /// <summary>
    /// La petición viene de un token de API sin acceso total. Un token sin permiso o con uno desconocido
    /// cuenta como limitado.
    /// </summary>
    public static bool EsTokenLimitado(this ClaimsPrincipal usuario) =>
        usuario.Identities.Any(i => i.AuthenticationType == ApiTokenAuthenticationHandler.Esquema)
        && usuario.FindFirstValue(ApiTokenAuthenticationHandler.ClaimPermiso) != PermisoApiToken.Total;
}
