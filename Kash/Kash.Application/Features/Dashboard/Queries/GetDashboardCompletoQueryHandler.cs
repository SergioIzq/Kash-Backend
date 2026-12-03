using Kash.Application.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using Kash.Shared.Application.Dtos;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Application.Features.Dashboard.Queries;

/// <summary>
/// Junta en una respuesta lo que antes el dashboard calculaba en el cliente con ~12 peticiones
/// (programados, cuentas, gastos de varios meses, presupuestos, objetivos, etiquetas). Las consultas van en paralelo.
/// </summary>
public sealed class GetDashboardCompletoQueryHandler : IQueryHandler<GetDashboardCompletoQuery, DashboardCompletoDto>
{
    private const int MesesComparacion = 3;
    private const decimal SubidaMinimaPorcentaje = 0.15m;
    private const decimal SubidaMinimaEuros = 20m;
    private const int DiasProximos = 7;
    private const int MaxObjetivos = 3;

    private readonly IDashboardRepository _dashboardRepository;
    private readonly IPresupuestoCategoriaRepository _presupuestoRepository;
    private readonly IObjetivoAhorroRepository _objetivoRepository;

    public GetDashboardCompletoQueryHandler(
        IDashboardRepository dashboardRepository,
        IPresupuestoCategoriaRepository presupuestoRepository,
        IObjetivoAhorroRepository objetivoRepository)
    {
        _dashboardRepository = dashboardRepository;
        _presupuestoRepository = presupuestoRepository;
        _objetivoRepository = objetivoRepository;
    }

    public async Task<Result<DashboardCompletoDto>> Handle(GetDashboardCompletoQuery request, CancellationToken cancellationToken)
    {
        if (request.UsuarioId == Guid.Empty)
            return Result.Failure<DashboardCompletoDto>(Error.Validation("El ID del usuario no puede estar vacío."));

        var hoy = request.Hoy.Date;
        var inicioMes = new DateTime(hoy.Year, hoy.Month, 1);
        var u = request.UsuarioId;

        try
        {
            // Cada repositorio abre su propia conexión, así que pueden ir a la vez.
            var resumenTask = _dashboardRepository.GetDashboardResumenAsync(u, cancellationToken: cancellationToken);
            var programadosTask = _dashboardRepository.GetProgramadosActivosAsync(u, cancellationToken);
            var gastosMesesTask = _dashboardRepository.GetGastosCategoriaMesesAsync(u, hoy, MesesComparacion, cancellationToken);
            var categoriasTask = _dashboardRepository.GetGastosCategoriaEtiquetasAsync(u, inicioMes, hoy, cancellationToken);
            var presupuestosTask = _presupuestoRepository.GetByUsuarioAsync(u, cancellationToken);
            var objetivosTask = _objetivoRepository.GetByUsuarioAsync(u, cancellationToken);
            var programadosCuentaTask = _dashboardRepository.GetProgramadosConCuentaAsync(u, cancellationToken);
            var gastoCuentaTask = _dashboardRepository.GetGastoPorCuentaAsync(u, inicioMes, MesesComparacion, cancellationToken);
            await Task.WhenAll(resumenTask, programadosTask, gastosMesesTask, categoriasTask, presupuestosTask, objetivosTask, programadosCuentaTask, gastoCuentaTask);

            var resumen = await resumenTask;
            if (resumen == null)
                return Result.Failure<DashboardCompletoDto>(Error.NotFound("No se pudo generar el resumen del dashboard."));

            var gastosMeses = await gastosMesesTask;

            // Hasta fin de mes (previsión) o 7 días (próximos cargos), lo que llegue más lejos.
            var finMes = inicioMes.AddMonths(1).AddSeconds(-1);
            var finProximos = hoy.AddDays(DiasProximos + 1).AddSeconds(-1);
            var hasta = finMes > finProximos ? finMes : finProximos;
            var programados = (await programadosTask)
                .SelectMany(p => OcurrenciasProgramado.EnRango(p.FechaEjecucion, p.Frecuencia, hoy.AddSeconds(-1), hasta)
                    .Select(fecha => new MovimientoProgramadoDto
                    {
                        Fecha = fecha,
                        Tipo = p.Tipo,
                        Concepto = p.Concepto,
                        Importe = p.Importe,
                        Inversion = EsCategoriaInversion(p.CategoriaNombre)
                    }))
                .OrderBy(m => m.Fecha)
                .ToList();

            return Result.Success(new DashboardCompletoDto
            {
                Resumen = resumen,
                Programados = programados,
                Ritmo = CalcularRitmo(gastosMeses),
                Presupuestos = (await presupuestosTask).ToList(),
                GastadoMes = gastosMeses
                    .Where(g => g.MesCompleto != 0)
                    .Select(g => new GastadoCategoriaDto { CategoriaId = g.CategoriaId, CategoriaNombre = g.CategoriaNombre, Gastado = g.MesCompleto })
                    .ToList(),
                Objetivos = (await objetivosTask).Where(o => o.ImporteAhorrado < o.ImporteObjetivo).Take(MaxObjetivos).ToList(),
                GastosCategoria = (await categoriasTask).ToList(),
                Prevision = PrevisionSaldo.Calcular(resumen.Cuentas, await programadosCuentaTask, await gastoCuentaTask, hoy, MesesComparacion)
            });
        }
        catch (Exception ex)
        {
            return Result.Failure<DashboardCompletoDto>(Error.Failure("Dashboard.Error", "Error al obtener el dashboard", ex.Message));
        }
    }

    /// <summary>
    /// Compara lo gastado este mes hasta hoy con los mismos días de los 3 meses anteriores
    /// (comparar con meses completos haría que a principio de mes todo pareciera bajar).
    /// </summary>
    private static RitmoGastoDto CalcularRitmo(IReadOnlyList<GastoCategoriaMesesFila> filas)
    {
        var consumo = filas.Where(f => !EsCategoriaInversion(f.CategoriaNombre)).ToList();
        var totalMes = consumo.Sum(f => f.MesHastaHoy);
        var media = consumo.Sum(f => f.AnterioresMismosDias) / MesesComparacion;

        var subidas = consumo
            .Where(f => f.MesHastaHoy != 0)
            .Select(f => new { f.CategoriaNombre, Actual = f.MesHastaHoy, Media = f.AnterioresMismosDias / MesesComparacion })
            .Where(f => f.Media > 0 && f.Actual - f.Media >= SubidaMinimaEuros && (f.Actual - f.Media) / f.Media >= SubidaMinimaPorcentaje)
            .OrderByDescending(f => f.Actual - f.Media)
            .Take(3)
            .Select(f => new VariacionCategoriaDto { CategoriaNombre = f.CategoriaNombre, Actual = f.Actual, Media = f.Media, Variacion = (f.Actual - f.Media) / f.Media })
            .ToList();

        return new RitmoGastoDto
        {
            TotalMes = totalMes,
            MediaMismoPeriodo = media,
            Variacion = media > 0 ? (totalMes - media) / media : null,
            Subidas = subidas
        };
    }

    /// <summary>"Inversión"/"Inversiones" mueven dinero entre cuenta y cartera: no son consumo (mismo criterio que el resumen).</summary>
    internal static bool EsCategoriaInversion(string? nombre) =>
        (nombre ?? string.Empty).StartsWith("inversi", StringComparison.OrdinalIgnoreCase);
}

public sealed class GetGastosCategoriaQueryHandler : IQueryHandler<GetGastosCategoriaQuery, List<GastoCategoriaEtiquetasDto>>
{
    private readonly IDashboardRepository _dashboardRepository;

    public GetGastosCategoriaQueryHandler(IDashboardRepository dashboardRepository)
    {
        _dashboardRepository = dashboardRepository;
    }

    public async Task<Result<List<GastoCategoriaEtiquetasDto>>> Handle(GetGastosCategoriaQuery request, CancellationToken cancellationToken)
    {
        if (request.Hasta < request.Desde)
            return Result.Failure<List<GastoCategoriaEtiquetasDto>>(Error.Validation("La fecha de fin debe ser posterior a la fecha de inicio."));
        if ((request.Hasta - request.Desde).TotalDays > 366)
            return Result.Failure<List<GastoCategoriaEtiquetasDto>>(Error.Validation("El rango de fechas no puede exceder un año."));

        var filas = await _dashboardRepository.GetGastosCategoriaEtiquetasAsync(request.UsuarioId, request.Desde, request.Hasta, cancellationToken);
        return Result.Success(filas.ToList());
    }
}

/// <summary>Fechas en las que se ejecutará un programado (mismo cálculo que hacía el cliente).</summary>
public static class OcurrenciasProgramado
{
    /// <summary>
    /// Fechas dentro de (desde, hasta]. <paramref name="fechaEjecucion"/> es la próxima ejecución prevista;
    /// si se quedó en el pasado se avanza según la frecuencia hasta la primera fecha del rango.
    /// </summary>
    public static IEnumerable<DateTime> EnRango(DateTime fechaEjecucion, string frecuencia, DateTime desde, DateTime hasta)
    {
        var fecha = fechaEjecucion;
        // Límite de vueltas por seguridad (un programado diario muy antiguo).
        for (var i = 1; fecha <= hasta && i <= 2000; i++)
        {
            if (fecha > desde) yield return fecha;
            fecha = Avanzar(fechaEjecucion, frecuencia, i);
        }
    }

    private static DateTime Avanzar(DateTime ancla, string frecuencia, int pasos) =>
        (frecuencia ?? string.Empty).ToUpperInvariant() switch
        {
            "DIARIO" => ancla.AddDays(pasos),
            "SEMANAL" => ancla.AddDays(7 * pasos),
            "ANUAL" => ancla.AddYears(pasos),
            // Mensual sin desbordar: AddMonths ya lleva el día 31 al último día de los meses cortos.
            _ => ancla.AddMonths(pasos)
        };
}
