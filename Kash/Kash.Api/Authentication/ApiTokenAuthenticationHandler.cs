using System.Security.Claims;
using System.Text.Encodings.Web;
using Kash.Application.Interfaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Kash.Api.Authentication;

public sealed class ApiTokenAuthenticationSchemeOptions : AuthenticationSchemeOptions
{
}

/// <summary>
/// Autentica peticiones con el token de API personal del usuario (ver token-personal-api).
/// Emite los mismos claims (sub, email, NameIdentifier) que <c>KernelJwtTokenGenerator</c> para
/// que <c>AbsController.GetCurrentUserId()/RequireCurrentUserId()</c> funcionen sin cambios, más el permiso
/// del token, que aplica <see cref="PermisoApiTokenRequirement"/>.
/// </summary>
public sealed class ApiTokenAuthenticationHandler : AuthenticationHandler<ApiTokenAuthenticationSchemeOptions>
{
    public const string Esquema = "ApiToken";
    public const string ClaimPermiso = "api_token_permiso";

    private const string BearerPrefix = "Bearer ";

    private readonly IApiTokenService _tokens;

    public ApiTokenAuthenticationHandler(
        IOptionsMonitor<ApiTokenAuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IApiTokenService tokens)
        : base(options, logger, encoder)
    {
        _tokens = tokens;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var authHeader = Request.Headers.Authorization.ToString();

        if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var token = authHeader[BearerPrefix.Length..].Trim();

        if (string.IsNullOrEmpty(token))
        {
            return AuthenticateResult.NoResult();
        }

        var identidad = await _tokens.IdentificarAsync(token, Context.RequestAborted);

        if (identidad is null)
        {
            return AuthenticateResult.Fail("Token de API inválido.");
        }

        var claims = new[]
        {
            new Claim("sub", identidad.UsuarioId.ToString()),
            new Claim(ClaimTypes.NameIdentifier, identidad.UsuarioId.ToString()),
            new Claim("email", identidad.Correo),
            new Claim(ClaimPermiso, identidad.Permiso)
        };

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);

        return AuthenticateResult.Success(ticket);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Title = "Permiso insuficiente",
            Detail = "El token de API no tiene permiso para esta operación."
        }, options: null, contentType: "application/problem+json");
    }
}
