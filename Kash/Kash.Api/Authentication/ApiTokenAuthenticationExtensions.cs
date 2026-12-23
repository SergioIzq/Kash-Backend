using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

namespace Kash.Api.Authentication;

public static class ApiTokenAuthenticationExtensions
{
    private const string EsquemaCombinado = "SmartBearer";

    /// <summary>
    /// Token de API personal (token-personal-api): esquema adicional + policy scheme que enruta entre el JWT de
    /// sesión del Kernel y el token de API según la forma del Bearer recibido (un JWT siempre tiene 3 segmentos
    /// separados por '.'; el token de API, base64url, no). No se toca AddKernelJwtAuthentication (paquete externo):
    /// se sustituye el esquema por defecto que configuró, para que <c>[Authorize]</c> siga funcionando igual en todos
    /// los controladores. Llamar después de AddKernelJwtAuthentication.
    /// </summary>
    public static IServiceCollection AddApiTokenAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication()
            .AddScheme<ApiTokenAuthenticationSchemeOptions, ApiTokenAuthenticationHandler>(ApiTokenAuthenticationHandler.Esquema, _ => { })
            .AddPolicyScheme(EsquemaCombinado, "JWT de sesión o token de API personal", options =>
            {
                options.ForwardDefaultSelector = context =>
                {
                    var authHeader = context.Request.Headers.Authorization.ToString();

                    if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    {
                        return JwtBearerDefaults.AuthenticationScheme;
                    }

                    var token = authHeader["Bearer ".Length..].Trim();
                    var isJwtShaped = token.Count(c => c == '.') == 2;

                    return isJwtShaped ? JwtBearerDefaults.AuthenticationScheme : ApiTokenAuthenticationHandler.Esquema;
                };
            });

        services.Configure<AuthenticationOptions>(options =>
        {
            options.DefaultAuthenticateScheme = EsquemaCombinado;
            options.DefaultChallengeScheme = EsquemaCombinado;
        });

        // El permiso del token se comprueba en la política por defecto, la de todos los [Authorize]: una escritura
        // nueva queda cerrada a los tokens limitados sin tener que anotarla.
        services.Configure<AuthorizationOptions>(options =>
            options.DefaultPolicy = new AuthorizationPolicyBuilder(options.DefaultPolicy)
                .AddRequirements(new PermisoApiTokenRequirement())
                .Build());

        return services;
    }
}
