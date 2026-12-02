using Kash.Application.Features.Dashboard.Queries;
using SergioIzq.AspNetCore.Kernel.Controllers;
using Kash.Shared.Application.Dtos;
using SergioIzq.Domain.Kernel.Abstractions.Results; // Para Result y Error
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kash.Api.Controllers;

/// <summary>
/// Controller para el dashboard con métricas y resumen del usuario.
/// </summary>
[Authorize]
[ApiController]
[Route("api/dashboard")]
public class DashboardController : AbsController
{
    public DashboardController(ISender sender) : base(sender)
    {
    }

    /// <summary>
    /// Obtiene el resumen completo del dashboard.
    /// Cacheado por 1 minuto para evitar sobrecarga en base de datos.
    /// </summary>
    [HttpGet("resumen")]
    [ProducesResponseType(typeof(DashboardResumenDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetResumen(
        [FromQuery] DateTime? fechaInicio = null,
        [FromQuery] DateTime? fechaFin = null,
        [FromQuery] Guid? cuentaId = null,
        [FromQuery] Guid? categoriaId = null)
    {
        // 1. Obtener Usuario (Helper base)
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;

        // 2. Validación de fechas (Regla de presentación/api)
        // Usamos Result.Failure con Error.Validation para mantener el formato estándar
        if (fechaInicio.HasValue && fechaFin.HasValue && fechaFin < fechaInicio)
        {
            return BadRequest(Result.Failure(Error.Validation("La fecha de fin debe ser posterior a la fecha de inicio.")));
        }

        var query = new GetDashboardResumenQuery(
            usuarioId,
            fechaInicio,
            fechaFin,
            cuentaId,
            categoriaId);

        return await SendAndHandleAsync(query);
    }

    /// <summary>
    /// Todo lo que muestra el dashboard en una sola petición: resumen, programados, ritmo de gasto,
    /// presupuestos, objetivos y gasto por categoría del mes.
    /// </summary>
    /// <param name="hoy">Fecha local del usuario (yyyy-MM-dd). Si falta o está lejos de la del servidor, se usa la del servidor.</param>
    [HttpGet("completo")]
    [ProducesResponseType(typeof(DashboardCompletoDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCompleto([FromQuery] DateTime? hoy = null)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;

        // Solo se acepta la fecha del cliente para corregir la zona horaria (±1 día respecto al servidor).
        var servidor = DateTime.UtcNow.Date;
        var fecha = hoy.HasValue && Math.Abs((hoy.Value.Date - servidor).TotalDays) <= 1 ? hoy.Value.Date : servidor;

        return await SendAndHandleAsync(new GetDashboardCompletoQuery(usuarioId, fecha));
    }

    /// <summary>
    /// Gastos entre dos días (ambos incluidos) agrupados por categoría y etiquetas.
    /// </summary>
    [HttpGet("gastos-categoria")]
    [ProducesResponseType(typeof(List<GastoCategoriaEtiquetasDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetGastosCategoria([FromQuery] DateTime desde, [FromQuery] DateTime hasta)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return await SendAndHandleAsync(new GetGastosCategoriaQuery(usuarioId, desde.Date, hasta.Date));
    }

    /// <summary>
    /// Obtiene el histórico de los últimos N meses.
    /// </summary>
    [HttpGet("historico")]
    public async Task<IActionResult> GetHistorico([FromQuery] int meses = 6)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;

        // Validación de rango
        if (meses < 1 || meses > 12)
        {
            return BadRequest(Result.Failure(Error.Validation("El número de meses debe estar entre 1 y 12.")));
        }

        // Reutilizamos la query principal (o podrías crear una específica GetDashboardHistoryQuery para ser más eficiente)
        var query = new GetDashboardResumenQuery(usuarioId);
        var result = await _sender.Send(query);

        if (result.IsFailure)
        {
            return HandleResult(result);
        }

        // 3. Filtrado y transformación de la respuesta
        // Envolvemos la lista en un Result.Success para mantener la consistencia del JSON
        var historico = result.Value.HistoricoUltimos6Meses.Take(meses).ToList();

        return HandleResult(Result.Success(historico));
    }
}
