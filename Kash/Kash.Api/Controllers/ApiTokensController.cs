using Kash.Application.Interfaces;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Api.Controllers;

/// <summary>
/// Tokens de API personales, para integraciones de larga duración (p. ej. un Atajo de iOS) que no pueden
/// depender del JWT de sesión.
/// </summary>
[Authorize]
[ApiController]
[Route("api/auth/api-tokens")]
public class ApiTokensController : AbsController
{
    private readonly IApiTokenService _tokens;

    public ApiTokensController(ISender sender, IApiTokenService tokens) : base(sender) => _tokens = tokens;

    /// <summary>Tokens activos del usuario, sin su valor.</summary>
    [HttpGet]
    public async Task<IActionResult> Listar(CancellationToken ct)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return HandleResult(Result.Success(await _tokens.ListarAsync(usuarioId, ct)));
    }

    /// <summary>Crea un token. Su valor en claro solo se devuelve en esta respuesta.</summary>
    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] CrearApiTokenRequest request, CancellationToken ct)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return HandleResult(await _tokens.CrearAsync(usuarioId, request.Nombre, request.Permiso, ct));
    }

    /// <summary>Revoca un token: deja de funcionar desde la siguiente petición.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Revocar(Guid id, CancellationToken ct)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return HandleResult(await _tokens.RevocarAsync(usuarioId, id, ct));
    }
}

public sealed record CrearApiTokenRequest(string? Nombre, string? Permiso);
