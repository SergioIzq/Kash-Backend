using Kash.Application.Features.PresupuestosCategoria.Commands;
using Kash.Application.Features.PresupuestosCategoria.Queries;
using SergioIzq.AspNetCore.Kernel.Controllers;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kash.Api.Controllers;

/// <summary>
/// Presupuestos mensuales por categoría. El gasto del mes lo calcula el cliente a partir
/// de los gastos del periodo, así que aquí solo se guardan los límites.
/// </summary>
[Authorize]
[ApiController]
[Route("api/presupuestos")]
public class PresupuestosController : AbsController
{
    public PresupuestosController(ISender sender) : base(sender)
    {
    }

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;

        return await SendAndHandleAsync(new GetPresupuestosCategoriaQuery { UsuarioId = usuarioId });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] PresupuestoCategoriaRequest request)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;

        var command = new CreatePresupuestoCategoriaCommand
        {
            CategoriaId = request.CategoriaId,
            ImporteMensual = request.ImporteMensual,
            UsuarioId = usuarioId
        };

        return await SendAndHandleAsync(command);
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ActualizarPresupuestoCategoriaRequest request)
    {
        var command = new UpdatePresupuestoCategoriaCommand
        {
            Id = id,
            ImporteMensual = request.ImporteMensual
        };

        return await SendAndHandleAsync(command);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        return await SendAndHandleAsync(new DeletePresupuestoCategoriaCommand(id));
    }
}

public record PresupuestoCategoriaRequest(Guid CategoriaId, decimal ImporteMensual);

public record ActualizarPresupuestoCategoriaRequest(decimal ImporteMensual);
