namespace Kash.Shared.Application.Dtos;

/// <summary>
/// Todo lo que pinta el dashboard en una sola respuesta: el resumen de siempre más la planificación
/// (programados, ritmo de gasto, presupuestos, objetivos y gasto por categoría del mes).
/// </summary>
public sealed record DashboardCompletoDto
{
    public DashboardResumenDto Resumen { get; init; } = new();

    /// <summary>
    /// Ejecuciones de gastos e ingresos programados activos desde hoy (incluido) hasta fin de mes
    /// o dentro de 7 días, lo que llegue más lejos. El cliente filtra las que ya han pasado hoy.
    /// </summary>
    public List<MovimientoProgramadoDto> Programados { get; init; } = new();

    public RitmoGastoDto Ritmo { get; init; } = new();

    public List<PresupuestoCategoriaListadoDto> Presupuestos { get; init; } = new();

    /// <summary>Gastado en el mes natural por categoría (todo el mes, para comparar con los presupuestos).</summary>
    public List<GastadoCategoriaDto> GastadoMes { get; init; } = new();

    /// <summary>Hasta 3 objetivos de ahorro sin completar.</summary>
    public List<ObjetivoAhorroDto> Objetivos { get; init; } = new();

    /// <summary>Gastos del mes hasta hoy agrupados por categoría y etiquetas.</summary>
    public List<GastoCategoriaEtiquetasDto> GastosCategoria { get; init; } = new();

    /// <summary>Saldo previsto de cada cuenta en los próximos 30 días (ver PrevisionSaldo).</summary>
    public List<PrevisionCuentaDto> Prevision { get; init; } = new();
}

public sealed record PrevisionCuentaDto
{
    public Guid CuentaId { get; init; }
    public string Nombre { get; init; } = string.Empty;
    public decimal SaldoActual { get; init; }
    /// <summary>Saldo previsto dentro de 30 días.</summary>
    public decimal SaldoPrevisto { get; init; }
    /// <summary>Punto más bajo en esos 30 días y cuándo.</summary>
    public decimal SaldoMinimo { get; init; }
    public DateTime FechaMinimo { get; init; }
    /// <summary>Primer día en que el saldo previsto queda en negativo; null si no llega a pasar.</summary>
    public DateTime? FechaNegativo { get; init; }
    /// <summary>Programados que entran (ingresos y traspasos recibidos) en los 30 días.</summary>
    public decimal Entradas { get; init; }
    /// <summary>Programados que salen (gastos y traspasos enviados) en los 30 días.</summary>
    public decimal Salidas { get; init; }
    /// <summary>Gasto no programado estimado en los 30 días (media de los últimos meses).</summary>
    public decimal GastoVariable { get; init; }
}

public sealed record MovimientoProgramadoDto
{
    public DateTime Fecha { get; init; }
    /// <summary>"gasto" o "ingreso".</summary>
    public string Tipo { get; init; } = string.Empty;
    public string Concepto { get; init; } = string.Empty;
    public decimal Importe { get; init; }
    /// <summary>Compra/venta de inversiones: mueve el saldo de la cuenta, pero no es gasto ni ingreso.</summary>
    public bool Inversion { get; init; }
}

/// <summary>Gasto de este mes hasta hoy frente a la media de los mismos días de los 3 meses anteriores.</summary>
public sealed record RitmoGastoDto
{
    public decimal TotalMes { get; init; }
    public decimal MediaMismoPeriodo { get; init; }
    /// <summary>0,12 = +12 %. Null si no hay meses anteriores con gasto.</summary>
    public decimal? Variacion { get; init; }
    public List<VariacionCategoriaDto> Subidas { get; init; } = new();
}

public sealed record VariacionCategoriaDto
{
    public string CategoriaNombre { get; init; } = string.Empty;
    public decimal Actual { get; init; }
    public decimal Media { get; init; }
    public decimal Variacion { get; init; }
}

public sealed record GastadoCategoriaDto
{
    public Guid CategoriaId { get; init; }
    public string CategoriaNombre { get; init; } = string.Empty;
    public decimal Gastado { get; init; }
}

public sealed record GastoCategoriaEtiquetasDto
{
    public string CategoriaNombre { get; init; } = string.Empty;
    /// <summary>Etiquetas separadas por comas, o cadena vacía.</summary>
    public string Etiquetas { get; init; } = string.Empty;
    public decimal Total { get; init; }
    public int N { get; init; }
}
