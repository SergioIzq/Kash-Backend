using Kash.Application.Features.Tickets;
using Kash.Domain.Errors;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SergioIzq.AspNetCore.Kernel.Controllers;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/tickets")]
public class TicketsController : AbsController
{
    /// <summary>Política de Program.cs: unas 10 lecturas por minuto y usuario, para no gastar la cuota F0.</summary>
    public const string PoliticaLectura = "tickets-lectura";

    public TicketsController(ISender sender) : base(sender)
    {
    }

    /// <summary>
    /// Lee importe, fecha y proveedor de un ticket (foto o PDF) para prerrellenar un gasto. No guarda el archivo.
    /// 400 Ticket.ArchivoNoValido · 503 Ticket.LecturaNoDisponible (Azure caído, sin cuota o sin configurar).
    /// </summary>
    [HttpPost("leer")]
    [EnableRateLimiting(PoliticaLectura)]
    public async Task<IActionResult> Leer([FromForm] LeerTicketRequest request, CancellationToken cancellationToken)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;

        var file = request.File;
        if (file is null)
            return BadRequest(Result.Failure(TicketErrors.ArchivoNoValido));

        await using var stream = file.OpenReadStream();
        var result = await _sender.Send(new LeerTicketCommand(stream, file.ContentType, file.Length) { UsuarioId = usuarioId }, cancellationToken);

        // El kernel no tiene ErrorType para 503.
        if (result.IsFailure && result.Error.Code == TicketErrors.LecturaNoDisponible.Code)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Result.Failure(result.Error));

        return HandleResult(result);
    }
}

public sealed class LeerTicketRequest
{
    public IFormFile? File { get; set; }
}
