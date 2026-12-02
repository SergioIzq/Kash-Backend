using Kash.Application.Features.ObjetivosAhorro;
using SergioIzq.AspNetCore.Kernel.Controllers;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kash.Api.Controllers;

/// <summary>Objetivos de ahorro: meta, lo ahorrado y fecha límite opcional.</summary>
[Authorize]
[ApiController]
[Route("api/objetivos")]
public class ObjetivosController : AbsController
{
    public ObjetivosController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return await SendAndHandleAsync(new GetObjetivosAhorroQuery { UsuarioId = usuarioId });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] ObjetivoAhorroRequest request)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        var command = new CrearObjetivoAhorroCommand(request.Nombre, request.ImporteObjetivo, request.ImporteAhorrado, request.FechaLimite, request.CuentaId) { UsuarioId = usuarioId };
        return await SendAndHandleAsync(command);
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ObjetivoAhorroRequest request)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        var command = new ActualizarObjetivoAhorroCommand(id, request.Nombre, request.ImporteObjetivo, request.ImporteAhorrado, request.FechaLimite, request.CuentaId) { UsuarioId = usuarioId };
        return await SendAndHandleAsync(command);
    }

    [HttpPost("{id:guid}/aportar")]
    public async Task<IActionResult> Aportar(Guid id, [FromBody] AportarObjetivoRequest request)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return await SendAndHandleAsync(new AportarObjetivoAhorroCommand(id, request.Importe) { UsuarioId = usuarioId });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;
        return await SendAndHandleAsync(new EliminarObjetivoAhorroCommand(id) { UsuarioId = usuarioId });
    }
}

public record ObjetivoAhorroRequest(string Nombre, decimal ImporteObjetivo, decimal ImporteAhorrado, DateTime? FechaLimite, Guid? CuentaId = null);

public record AportarObjetivoRequest(decimal Importe);
