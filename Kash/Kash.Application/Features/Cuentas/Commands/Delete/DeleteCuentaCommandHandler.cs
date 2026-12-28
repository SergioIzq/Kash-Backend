using Kash.Application.Interfaces;
using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Commands;
using SergioIzq.Application.Kernel.Services;
using Kash.Shared.Application.Interfaces;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Features.Cuentas.Commands;

/// <summary>
/// Elimina una cuenta que no está en uso, junto con los movimientos de la papelera que la usan.
/// PropiedadBehavior ya ha respondido 404 si la cuenta no existe o es de otro usuario.
/// </summary>
public sealed class DeleteCuentaCommandHandler
    : DeleteCommandHandler<Cuenta, CuentaId, DeleteCuentaCommand>
{
    private readonly ICuentaWriteRepository _cuentas;
    private readonly IPapeleraService _papelera;
    private Result _sinUso = Result.Success();

    public DeleteCuentaCommandHandler(
        IUnitOfWork unitOfWork,
        ICuentaWriteRepository cuentas,
        ICacheService cacheService,
        IUserContext userContext,
        IPapeleraService papelera)
        : base(unitOfWork, cuentas, cacheService, userContext)
    {
        _cuentas = cuentas;
        _papelera = papelera;
    }

    /// <summary>
    /// Carga la cuenta real: el saldo es token de concurrencia y, con la entidad vacía del kernel, el DELETE no encuentra la fila.
    /// </summary>
    protected override async Task<Cuenta?> LoadEntityForDeletionAsync(Guid id, CancellationToken cancellationToken)
    {
        var cuenta = await _cuentas.GetByIdAsync(id, cancellationToken);
        if (cuenta is null) return null;

        // CanDelete es síncrono: el uso se consulta aquí y allí solo se devuelve.
        _sinUso = await _cuentas.ComprobarSinUsoAsync(cuenta.Id, cancellationToken);
        if (_sinUso.IsSuccess) await _papelera.PurgarCuentaAsync(cuenta.Id, cancellationToken);

        return cuenta;
    }

    protected override Result CanDelete(Cuenta entity) => _sinUso;
}


