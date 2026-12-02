using Kash.Application.Features.Movimientos.Commands.Import.Models;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using MediatR;

namespace Kash.Application.Features.Movimientos.Commands.Confirm;

/// <summary>
/// Crea los movimientos ya revisados y editados por el usuario, tal cual llegan.
/// <paramref name="SaldoYaIncluido"/>: el saldo actual de la cuenta ya refleja estos movimientos,
/// así que se registran sin moverlo (si no, se contarían dos veces).
/// </summary>
public sealed record ConfirmarMovimientosCommand(
    IReadOnlyList<MovimientoConfirmarDto> Movimientos,
    bool SaldoYaIncluido = false) : IRequest<Result<ImportarMovimientosResult>>;
