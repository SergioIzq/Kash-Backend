namespace Kash.Shared.Application.Dtos;

/// <summary>
/// Datos de los avisos de la campana en una sola respuesta. El cliente compone los textos y suma
/// lo del banco por revisar (que ya tiene cargado) a los presupuestos.
/// </summary>
public sealed record NotificacionesDatosDto
{
    public List<PresupuestoCategoriaListadoDto> Presupuestos { get; init; } = new();

    /// <summary>Gastado en el mes natural por categoría.</summary>
    public List<GastadoCategoriaDto> GastadoMes { get; init; } = new();

    /// <summary>Cargos de gastos programados de hoy (desde las 00:00) y mañana. El cliente quita los ya pasados.</summary>
    public List<MovimientoProgramadoDto> Cargos { get; init; } = new();

    /// <summary>Cuentas que, con lo programado, quedan en negativo en los próximos 30 días.</summary>
    public List<SaldoNegativoDto> Saldos { get; init; } = new();

    /// <summary>Cargos mensuales cuyo último cobro ha subido respecto a los anteriores.</summary>
    public List<SubidaPrecioDto> Subidas { get; init; } = new();
}

public sealed record SaldoNegativoDto
{
    public Guid CuentaId { get; init; }
    public string Nombre { get; init; } = string.Empty;
    public decimal SaldoActual { get; init; }
    public decimal Minimo { get; init; }
    public DateTime PrimerNegativo { get; init; }
}

public sealed record SubidaPrecioDto
{
    /// <summary>Concepto + nuevo importe: identifica esta subida concreta.</summary>
    public string Clave { get; init; } = string.Empty;
    public string ConceptoNombre { get; init; } = string.Empty;
    public decimal ImporteAnterior { get; init; }
    public decimal ImporteNuevo { get; init; }
    public decimal Variacion { get; init; }
}
