using Kash.Shared.Application.Dtos;

namespace Kash.Application.Interfaces;

/// <summary>
/// Datos opcionales de gastos/ingresos (etiquetas, ticket, parte compartida) en su propia tabla,
/// para no modificar la entidad ni las consultas existentes de Gasto/Ingreso.
/// </summary>
public interface IMovimientoExtraRepository
{
    Task<IReadOnlyList<MovimientoExtraDto>> GetByUsuarioAsync(Guid usuarioId, string tipo, CancellationToken cancellationToken = default);

    Task<MovimientoExtraDto?> GetAsync(Guid usuarioId, string tipo, Guid movimientoId, CancellationToken cancellationToken = default);

    /// <summary>Crea o actualiza etiquetas y parte compartida. False si el movimiento no es del usuario.</summary>
    Task<bool> GuardarAsync(Guid usuarioId, string tipo, Guid movimientoId, string? etiquetas, Guid? personaId, decimal? importePersona, CancellationToken cancellationToken = default);

    /// <summary>Guarda la URL del ticket. False si el movimiento no es del usuario.</summary>
    Task<bool> GuardarAdjuntoAsync(Guid usuarioId, string tipo, Guid movimientoId, string adjuntoUrl, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SaldoPersonaDto>> GetSaldosPersonasAsync(Guid usuarioId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Crea un ingreso de reembolso por cada gasto compartido pendiente, actualiza los saldos y marca
    /// los gastos como liquidados de forma atómica. Devuelve cuántos gastos se liquidaron.
    /// </summary>
    Task<int> LiquidarPersonaAsync(Guid usuarioId, Guid personaId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EtiquetaGastoFila>> GetEtiquetasGastosAsync(Guid usuarioId, CancellationToken cancellationToken = default);
}

/// <summary>Objetivos de ahorro del usuario.</summary>
public interface IObjetivoAhorroRepository
{
    Task<IReadOnlyList<ObjetivoAhorroDto>> GetByUsuarioAsync(Guid usuarioId, CancellationToken cancellationToken = default);

    Task<Guid> CrearAsync(Guid usuarioId, string nombre, decimal importeObjetivo, decimal importeAhorrado, DateTime? fechaLimite, Guid? cuentaId, CancellationToken cancellationToken = default);

    /// <summary>False si el objetivo no existe o no es del usuario.</summary>
    Task<bool> ActualizarAsync(Guid usuarioId, Guid id, string nombre, decimal importeObjetivo, decimal importeAhorrado, DateTime? fechaLimite, Guid? cuentaId, CancellationToken cancellationToken = default);

    /// <summary>Suma (o resta, si es negativo) al importe ahorrado sin bajar de cero.</summary>
    Task<bool> AportarAsync(Guid usuarioId, Guid id, decimal importe, CancellationToken cancellationToken = default);

    Task<bool> EliminarAsync(Guid usuarioId, Guid id, CancellationToken cancellationToken = default);
}
