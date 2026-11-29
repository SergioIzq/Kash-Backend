using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Commands;
using SergioIzq.Application.Kernel.Services;
using Kash.Shared.Application.Interfaces;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Features.PresupuestosCategoria.Commands;

public sealed class CreatePresupuestoCategoriaCommandHandler
    : AbsCreateCommandHandler<PresupuestoCategoria, PresupuestoCategoriaId, CreatePresupuestoCategoriaCommand>
{
    public CreatePresupuestoCategoriaCommandHandler(
        IUnitOfWork unitOfWork,
        IWriteRepository<PresupuestoCategoria, PresupuestoCategoriaId> writeRepository,
        ICacheService cacheService,
        IUserContext userContext)
        : base(unitOfWork, writeRepository, cacheService, userContext)
    {
    }

    protected override PresupuestoCategoria CreateEntity(
        CreatePresupuestoCategoriaCommand command,
        Dictionary<string, object>? dependencies = null)
    {
        var categoriaId = CategoriaId.Create(command.CategoriaId);
        if (categoriaId.IsFailure)
        {
            throw new ArgumentException(categoriaId.Error.Message);
        }

        var result = PresupuestoCategoria.Create(categoriaId.Value, command.ImporteMensual, UsuarioId.Create(command.UsuarioId).Value);

        // ArgumentException: la clase base la convierte en Error.Validation con este mensaje.
        if (result.IsFailure)
        {
            throw new ArgumentException(result.Error.Message);
        }

        return result.Value;
    }
}
