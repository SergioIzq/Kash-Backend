using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Commands;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Features.PresupuestosCategoria.Commands;

/// <summary>
/// Quita el presupuesto mensual de una categoría.
/// </summary>
public sealed record DeletePresupuestoCategoriaCommand(Guid Id)
    : AbsDeleteCommand<PresupuestoCategoria, PresupuestoCategoriaId>(Id);
