using Kash.Application.Features.Gastos.Commands;
using Kash.Application.Features.Ingresos.Commands;
using Kash.Domain;
using Kash.Shared.Application.Interfaces;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Services;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;

namespace Kash.Application.Features.Movimientos.Commands.Deshacer;

/// <summary>
/// Borra los movimientos de una importación. El borrado normal revierte su efecto en el saldo;
/// si se importaron con <paramref name="SaldoYaIncluido"/>, nunca lo movieron, así que se vuelve
/// a aplicar ese efecto para que el saldo quede como estaba.
/// </summary>
public sealed record DeshacerImportacionCommand(
    IReadOnlyList<Guid> GastoIds,
    IReadOnlyList<Guid> IngresoIds,
    bool SaldoYaIncluido) : IRequest<Result<DeshacerImportacionResult>>;

public sealed record DeshacerImportacionResult(int Borrados, int Fallidos);

public sealed class DeshacerImportacionCommandHandler
    : IRequestHandler<DeshacerImportacionCommand, Result<DeshacerImportacionResult>>
{
    private readonly ISender _sender;
    private readonly IWriteRepository<Gasto, GastoId> _gastoRepository;
    private readonly IWriteRepository<Ingreso, IngresoId> _ingresoRepository;
    private readonly IWriteRepository<Cuenta, CuentaId> _cuentaRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;
    private readonly ICacheService _cacheService;

    public DeshacerImportacionCommandHandler(
        ISender sender,
        IWriteRepository<Gasto, GastoId> gastoRepository,
        IWriteRepository<Ingreso, IngresoId> ingresoRepository,
        IWriteRepository<Cuenta, CuentaId> cuentaRepository,
        IUnitOfWork unitOfWork,
        IUserContext userContext,
        ICacheService cacheService)
    {
        _cacheService = cacheService;
        _sender = sender;
        _gastoRepository = gastoRepository;
        _ingresoRepository = ingresoRepository;
        _cuentaRepository = cuentaRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<DeshacerImportacionResult>> Handle(
        DeshacerImportacionCommand request,
        CancellationToken cancellationToken)
    {
        if (_userContext.UserId is null)
            return Result.Failure<DeshacerImportacionResult>(Error.Unauthorized("Usuario no autenticado."));

        // Efecto neto que el borrado revierte en cada cuenta (ingresos − gastos borrados).
        var revertido = new Dictionary<Guid, decimal>();
        var borrados = 0;
        var fallidos = 0;

        foreach (var id in request.GastoIds)
        {
            // Se lee antes de borrar para saber cuenta e importe (el borrado ya valida el usuario).
            var gasto = await _gastoRepository.GetByIdAsync(id, cancellationToken);
            if (gasto is not null && (await _sender.Send(new DeleteGastoCommand(id), cancellationToken)).IsSuccess)
            {
                borrados++;
                revertido[gasto.CuentaId.Value] = revertido.GetValueOrDefault(gasto.CuentaId.Value) - gasto.Importe.Valor;
            }
            else fallidos++;
        }

        foreach (var id in request.IngresoIds)
        {
            var ingreso = await _ingresoRepository.GetByIdAsync(id, cancellationToken);
            if (ingreso is not null && (await _sender.Send(new DeleteIngresoCommand(id), cancellationToken)).IsSuccess)
            {
                borrados++;
                revertido[ingreso.CuentaId.Value] = revertido.GetValueOrDefault(ingreso.CuentaId.Value) + ingreso.Importe.Valor;
            }
            else fallidos++;
        }

        if (request.SaldoYaIncluido)
        {
            // El borrado sumó los gastos y restó los ingresos; se deshace ese ajuste.
            foreach (var (cuentaId, neto) in revertido)
            {
                var cuenta = await _cuentaRepository.GetByIdAsync(cuentaId, cancellationToken);
                if (cuenta is null || neto == 0) continue;
                if (neto > 0) cuenta.Depositar(Cantidad.Create(neto).Value);
                else cuenta.Retirar(Cantidad.Create(-neto).Value);
                _cuentaRepository.Update(cuenta);
            }
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await _cacheService.RemoveAsync($"list_version:Cuenta:{_userContext.UserId}");
        }

        return Result.Success(new DeshacerImportacionResult(borrados, fallidos));
    }
}
