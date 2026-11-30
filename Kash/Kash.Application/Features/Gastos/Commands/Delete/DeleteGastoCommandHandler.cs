using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Commands;
using SergioIzq.Application.Kernel.Services;
using Kash.Shared.Application.Interfaces;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Features.Gastos.Commands;

/// <summary>
/// Manejador concreto para eliminar un Gasto.
/// Sobrescribe LoadEntityForDeletionAsync para cargar la entidad y disparar el evento MarkAsDeleted.
/// </summary>
public sealed class DeleteGastoCommandHandler
    : DeleteCommandHandler<Gasto, GastoId, DeleteGastoCommand>
{
    public DeleteGastoCommandHandler(
        IUnitOfWork unitOfWork,
     IWriteRepository<Gasto, GastoId> writeRepository,
        ICacheService cacheService,
        IUserContext userContext)
        : base(unitOfWork, writeRepository, cacheService, userContext)
    {
    }

    /// <summary>
    /// OVERRIDE: Cargamos la entidad real para poder disparar el evento de dominio.
    /// </summary>
    protected override async Task<Gasto?> LoadEntityForDeletionAsync(Guid id, CancellationToken cancellationToken)
    {
        // 1. Cargar la entidad real desde la base de datos
        var gasto = await _writeRepository.GetByIdAsync(id, cancellationToken);

        // Mismo 404 si no existe o es de otro usuario: no se revela cuál.
        if (gasto == null || gasto.UsuarioId.Value != _userContext.UserId)
        {
            return null;
        }

        // 2. Marcar como eliminado y disparar evento de dominio
        gasto.MarkAsDeleted();

        return gasto;
    }
}


