using Kash.Application.Interfaces;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;

namespace Kash.Api.Controllers;

/// <summary>
/// Avisos de la campana leídos y descartados, compartidos entre los dispositivos del usuario.
/// Llama directamente a <see cref="INotificacionesEstadoService"/>, como <see cref="BancaController"/>.
/// </summary>
[Authorize]
[ApiController]
[Route("api/notificaciones/estado")]
public class NotificacionesEstadoController : AbsController
{
    private readonly INotificacionesEstadoService _estado;

    public NotificacionesEstadoController(ISender sender, INotificacionesEstadoService estado) : base(sender) => _estado = estado;

    [HttpGet]
    [ProducesResponseType(typeof(NotificacionesEstado), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (RequireCurrentUserId(out var u) is { } unauthorized) return unauthorized;
        return Ok(await _estado.GetAsync(u, ct));
    }

    [HttpPost("leidas")]
    public async Task<IActionResult> MarcarLeidas([FromBody] ClavesNotificacionRequest request, CancellationToken ct)
    {
        if (RequireCurrentUserId(out var u) is { } unauthorized) return unauthorized;
        await _estado.MarcarAsync(u, request.Claves ?? [], descartar: false, ct);
        return NoContent();
    }

    [HttpPost("descartadas")]
    public async Task<IActionResult> Descartar([FromBody] ClavesNotificacionRequest request, CancellationToken ct)
    {
        if (RequireCurrentUserId(out var u) is { } unauthorized) return unauthorized;
        await _estado.MarcarAsync(u, request.Claves ?? [], descartar: true, ct);
        return NoContent();
    }
}

public record ClavesNotificacionRequest(IReadOnlyList<string>? Claves);
