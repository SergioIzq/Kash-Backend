using Kash.Application.Features.Notificaciones;
using Kash.Shared.Application.Dtos;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;

namespace Kash.Api.Controllers;

/// <summary>Avisos de la campana (presupuestos, cargos de hoy y mañana, saldos en negativo y subidas de precio).</summary>
[Authorize]
[ApiController]
[Route("api/notificaciones")]
public class NotificacionesController : AbsController
{
    public NotificacionesController(ISender sender) : base(sender)
    {
    }

    /// <param name="hoy">Fecha local del usuario (yyyy-MM-dd). Si falta o está lejos de la del servidor, se usa la del servidor.</param>
    [HttpGet]
    [ProducesResponseType(typeof(NotificacionesDatosDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get([FromQuery] DateTime? hoy = null)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;

        var servidor = DateTime.UtcNow.Date;
        var fecha = hoy.HasValue && Math.Abs((hoy.Value.Date - servidor).TotalDays) <= 1 ? hoy.Value.Date : servidor;
        return await SendAndHandleAsync(new GetNotificacionesDatosQuery(usuarioId, fecha));
    }
}
