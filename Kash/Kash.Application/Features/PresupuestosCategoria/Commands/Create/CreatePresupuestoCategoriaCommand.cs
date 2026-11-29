using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Commands;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Features.PresupuestosCategoria.Commands;

/// <summary>
/// Fija el presupuesto mensual de una categoría.
/// </summary>
public sealed record CreatePresupuestoCategoriaCommand : AbsCreateCommand<PresupuestoCategoria, PresupuestoCategoriaId>
{
    public required Guid CategoriaId { get; init; }
    public required decimal ImporteMensual { get; init; }
    public required Guid UsuarioId { get; init; }
}
