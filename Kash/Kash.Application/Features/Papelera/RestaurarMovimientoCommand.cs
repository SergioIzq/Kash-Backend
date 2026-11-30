using Kash.Application.Interfaces;
using Kash.Domain.Errors;
using MediatR;
using SergioIzq.Application.Kernel.Services;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Kash.Application.Features.Papelera;

/// <summary>El nombre coincide con el de la entidad: lo usa la clave de caché del kernel.</summary>
public enum TipoMovimiento { Gasto, Ingreso, Traspaso }

/// <summary>
/// Deshace el borrado lógico de un movimiento ("Deshacer" del frontend). Devuelve el id, igual que el alta.
/// </summary>
public sealed record RestaurarMovimientoCommand(TipoMovimiento Tipo, Guid Id) : IRequest<Result<Guid>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class RestaurarMovimientoCommandHandler : IRequestHandler<RestaurarMovimientoCommand, Result<Guid>>
{
    private readonly IPapeleraService _papelera;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICacheService _cacheService;

    public RestaurarMovimientoCommandHandler(IPapeleraService papelera, IUnitOfWork unitOfWork, ICacheService cacheService)
    {
        _papelera = papelera;
        _unitOfWork = unitOfWork;
        _cacheService = cacheService;
    }

    public async Task<Result<Guid>> Handle(RestaurarMovimientoCommand request, CancellationToken cancellationToken)
    {
        var movimiento = await _papelera.GetEliminadoAsync(request.Tipo, request.Id, request.UsuarioId, cancellationToken);
        if (movimiento is null)
            return Result.Failure<Guid>(MovimientoErrors.NoRestaurable);

        if (movimiento.DeletedAt < DateTime.UtcNow - _papelera.VentanaRestauracion)
            return Result.Failure<Guid>(MovimientoErrors.RestauracionNoPosible);

        // Restaurar lanza el mismo evento que el alta: el saldo se reaplica en la misma transacción.
        movimiento.Restaurar();
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // Mismas claves que invalida el kernel al crear/eliminar, para que el listado cacheado lo muestre.
        await _cacheService.RemoveAsync($"{request.Tipo}:{request.Id}");
        await _cacheService.RemoveAsync($"list_version:{request.Tipo}:{request.UsuarioId}");

        return Result.Success(request.Id);
    }
}
