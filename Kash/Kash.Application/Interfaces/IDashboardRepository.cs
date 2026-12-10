using Kash.Shared.Application.Dtos;

namespace Kash.Application.Interfaces;

/// <summary>
/// Interfaz para el repositorio de Dashboard en la capa de Application.
/// </summary>
public interface IDashboardRepository
{
    /// <summary>
    /// Obtiene el resumen completo del dashboard para un usuario con filtros opcionales.
    /// </summary>
    /// <param name="usuarioId">ID del usuario</param>
    /// <param name="fechaInicio">Fecha de inicio del período (opcional, default: primer día del mes actual)</param>
    /// <param name="fechaFin">Fecha de fin del período (opcional, default: último día del mes actual)</param>
    /// <param name="cuentaId">Filtrar por cuenta específica (opcional)</param>
    /// <param name="categoriaId">Filtrar por categoría específica (opcional)</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    Task<DashboardResumenDto?> GetDashboardResumenAsync(
        Guid usuarioId,
        DateTime? fechaInicio = null,
        DateTime? fechaFin = null,
        Guid? cuentaId = null,
        Guid? categoriaId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Gastos e ingresos programados activos (sin calcular aún sus fechas).</summary>
    Task<IReadOnlyList<ProgramadoActivoFila>> GetProgramadosActivosAsync(Guid usuarioId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Para la previsión de saldo: lo gastado por cuenta (sin inversiones) en los <paramref name="mesesAnteriores"/>
    /// meses completos anteriores a <paramref name="inicioMes"/>.
    /// </summary>
    Task<IReadOnlyList<GastoCuentaFila>> GetGastoPorCuentaAsync(Guid usuarioId, DateTime inicioMes, int mesesAnteriores, CancellationToken cancellationToken = default);

    /// <summary>
    /// Por categoría: gastado del mes natural de <paramref name="hoy"/>, gastado este mes hasta hoy y lo gastado en
    /// los mismos días (1..día de hoy) de los <paramref name="mesesAnteriores"/> meses anteriores.
    /// </summary>
    Task<IReadOnlyList<GastoCategoriaMesesFila>> GetGastosCategoriaMesesAsync(Guid usuarioId, DateTime hoy, int mesesAnteriores, CancellationToken cancellationToken = default);

    /// <summary>Gastos entre dos días (ambos incluidos) agrupados por categoría y etiquetas.</summary>
    Task<IReadOnlyList<GastoCategoriaEtiquetasDto>> GetGastosCategoriaEtiquetasAsync(Guid usuarioId, DateTime desde, DateTime hasta, CancellationToken cancellationToken = default);

    /// <summary>Cuentas con su saldo, para proyectar saldos.</summary>
    Task<IReadOnlyList<CuentaSaldoFila>> GetCuentasSaldoAsync(Guid usuarioId, CancellationToken cancellationToken = default);

    /// <summary>Gastos, ingresos y traspasos programados activos con sus cuentas.</summary>
    Task<IReadOnlyList<ProgramadoCuentaFila>> GetProgramadosConCuentaAsync(Guid usuarioId, CancellationToken cancellationToken = default);

    /// <summary>Gastos entre dos días (ambos incluidos) con su concepto, para detectar subidas de precio.</summary>
    Task<IReadOnlyList<GastoConceptoFila>> GetGastosConceptoAsync(Guid usuarioId, DateTime desde, DateTime hasta, CancellationToken cancellationToken = default);
}

public sealed class CuentaSaldoFila
{
    public Guid Id { get; init; }
    public string Nombre { get; init; } = string.Empty;
    public decimal Saldo { get; init; }
}

public sealed class ProgramadoCuentaFila
{
    /// <summary>"gasto", "ingreso" o "traspaso".</summary>
    public string Tipo { get; init; } = string.Empty;
    /// <summary>Cuenta del gasto/ingreso, u origen del traspaso.</summary>
    public Guid CuentaId { get; init; }
    public Guid? CuentaDestinoId { get; init; }
    public DateTime FechaEjecucion { get; init; }
    public string Frecuencia { get; init; } = string.Empty;
    public decimal Importe { get; init; }
    /// <summary>Solo ingresos de cuentas remuneradas: % anual sobre el saldo.</summary>
    public decimal? InteresAnual { get; init; }
    public string Concepto { get; init; } = string.Empty;
    /// <summary>Solo gastos: categoría del concepto (las inversiones no cuentan como gasto variable).</summary>
    public string CategoriaNombre { get; init; } = string.Empty;
    /// <summary>Fechas (yyyy-MM-dd, separadas por comas) de ocurrencias ya cumplidas por el banco: no se proyectan.</summary>
    public string? Cumplidas { get; init; }
}

public sealed class GastoConceptoFila
{
    public Guid ConceptoId { get; init; }
    public string ConceptoNombre { get; init; } = string.Empty;
    public DateTime Fecha { get; init; }
    public decimal Importe { get; init; }
}

public sealed class ProgramadoActivoFila
{
    /// <summary>"gasto" o "ingreso".</summary>
    public string Tipo { get; init; } = string.Empty;
    public DateTime FechaEjecucion { get; init; }
    public string Frecuencia { get; init; } = string.Empty;
    public decimal Importe { get; init; }
    public string Concepto { get; init; } = string.Empty;
    public string CategoriaNombre { get; init; } = string.Empty;
}

public sealed class GastoCuentaFila
{
    public Guid CuentaId { get; init; }
    public decimal Total { get; init; }
    /// <summary>Fecha del primer gasto del periodo (para no dividir entre meses en los que aún no se usaba la app).</summary>
    public DateTime Primera { get; init; }
}

public sealed class GastoCategoriaMesesFila
{
    public Guid CategoriaId { get; init; }
    public string CategoriaNombre { get; init; } = string.Empty;
    public decimal MesCompleto { get; init; }
    public decimal MesHastaHoy { get; init; }
    public decimal AnterioresMismosDias { get; init; }
}
