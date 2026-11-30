using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Commands;
using Kash.Shared.Application.Dtos;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Features.PresupuestosCategoria.Commands;

/// <summary>
/// Cambia el importe del presupuesto mensual de una categoría.
/// </summary>
public sealed record UpdatePresupuestoCategoriaCommand
    : AbsUpdateCommand<PresupuestoCategoria, PresupuestoCategoriaId, PresupuestoCategoriaDto>
{
    public required decimal ImporteMensual { get; init; }
}
