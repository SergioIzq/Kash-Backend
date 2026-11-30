using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Commands;
using SergioIzq.Application.Kernel.Services;
using Kash.Shared.Application.Dtos;
using Kash.Shared.Application.Interfaces;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Features.PresupuestosCategoria.Commands;

public sealed class UpdatePresupuestoCategoriaCommandHandler
    : AbsUpdateCommandHandler<PresupuestoCategoria, PresupuestoCategoriaId, PresupuestoCategoriaDto, UpdatePresupuestoCategoriaCommand>
{
    public UpdatePresupuestoCategoriaCommandHandler(
        IUnitOfWork unitOfWork,
        IWriteRepository<PresupuestoCategoria, PresupuestoCategoriaId> writeRepository,
        ICacheService cacheService,
        IUserContext userContext)
        : base(unitOfWork, writeRepository, cacheService, userContext)
    {
    }

    protected override void ApplyChanges(
        PresupuestoCategoria entity,
        UpdatePresupuestoCategoriaCommand command,
        Dictionary<string, object>? dependencies = null)
    {
        var result = entity.ActualizarImporte(command.ImporteMensual);
        if (result.IsFailure)
        {
            throw new ArgumentException(result.Error.Message);
        }
    }
}
