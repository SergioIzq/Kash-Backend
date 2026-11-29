using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Commands;
using SergioIzq.Application.Kernel.Services;
using Kash.Shared.Application.Interfaces;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Features.PresupuestosCategoria.Commands;

public sealed class DeletePresupuestoCategoriaCommandHandler
    : DeleteCommandHandler<PresupuestoCategoria, PresupuestoCategoriaId, DeletePresupuestoCategoriaCommand>
{
    public DeletePresupuestoCategoriaCommandHandler(
        IUnitOfWork unitOfWork,
        IWriteRepository<PresupuestoCategoria, PresupuestoCategoriaId> writeRepository,
        ICacheService cacheService,
        IUserContext userContext)
        : base(unitOfWork, writeRepository, cacheService, userContext)
    {
    }
}
