using Kash.Application.Features.MovimientosExtra;
using SergioIzq.AspNetCore.Kernel.Controllers;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kash.Api.Controllers;

/// <summary>
/// Etiquetas, foto del ticket y gastos compartidos de gastos/ingresos. Viven en su propia tabla
/// (movimientos_extra) para no tocar la entidad ni los listados existentes.
/// </summary>
[Authorize]
[ApiController]
[Route("api/movimientos-extra")]
public class MovimientosExtraController : AbsController
{
    private const long TamanoMaximoTicket = 8 * 1024 * 1024;

    public MovimientosExtraController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string tipo = "gasto")
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return await SendAndHandleAsync(new GetMovimientosExtraQuery(tipo) { UsuarioId = usuarioId });
    }

    [HttpPut("{tipo}/{movimientoId:guid}")]
    public async Task<IActionResult> Guardar(string tipo, Guid movimientoId, [FromBody] GuardarMovimientoExtraRequest request)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        var command = new GuardarMovimientoExtraCommand(tipo, movimientoId, request.Etiquetas, request.PersonaId, request.ImportePersona)
        {
            UsuarioId = usuarioId
        };
        return await SendAndHandleAsync(command);
    }

    [HttpPost("{tipo}/{movimientoId:guid}/ticket")]
    public async Task<IActionResult> SubirTicket(string tipo, Guid movimientoId, [FromForm] SubirTicketRequest request)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;

        var file = request.File;
        if (file is null || file.Length == 0)
            return BadRequest(Result.Failure(Error.Validation("No se ha proporcionado ningún archivo.")));
        if (!file.ContentType.StartsWith("image/") && file.ContentType != "application/pdf")
            return BadRequest(Result.Failure(Error.Validation("El ticket debe ser una imagen o un PDF.")));
        if (file.Length > TamanoMaximoTicket)
            return BadRequest(Result.Failure(Error.Validation("El ticket no puede exceder los 8 MB.")));

        using var stream = file.OpenReadStream();
        var command = new SubirTicketCommand(tipo, movimientoId, stream, file.FileName, file.ContentType) { UsuarioId = usuarioId };
        return HandleResult(await _sender.Send(command));
    }

    [HttpGet("saldos-personas")]
    public async Task<IActionResult> GetSaldosPersonas()
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return await SendAndHandleAsync(new GetSaldosPersonasQuery { UsuarioId = usuarioId });
    }

    [HttpPost("liquidar/{personaId:guid}")]
    public async Task<IActionResult> Liquidar(Guid personaId)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return await SendAndHandleAsync(new LiquidarPersonaCommand(personaId) { UsuarioId = usuarioId });
    }

    [HttpGet("etiquetas")]
    public async Task<IActionResult> GetEtiquetas()
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return await SendAndHandleAsync(new GetEtiquetasResumenQuery { UsuarioId = usuarioId });
    }
}

public record GuardarMovimientoExtraRequest(string? Etiquetas, Guid? PersonaId, decimal? ImportePersona);

public record SubirTicketRequest
{
    // "file" es el nombre del campo que envía el frontend en el FormData.
    public required IFormFile File { get; set; }
}
