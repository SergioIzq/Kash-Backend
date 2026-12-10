using System.Globalization;
using Kash.Application.Features.Dashboard.Queries;
using Kash.Application.Interfaces;
using Kash.Shared.Application.Dtos;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Application.Features.Notificaciones;

/// <summary>Datos de los avisos de la campana. <paramref name="Hoy"/> es la fecha local del usuario.</summary>
public sealed record GetNotificacionesDatosQuery(Guid UsuarioId, DateTime Hoy) : IQuery<NotificacionesDatosDto>;

/// <summary>
/// Sustituye a las ~6 peticiones con las que la campana calculaba los avisos en el cliente
/// (cuentas, los tres tipos de programados, presupuestos y 6 meses de gastos).
/// </summary>
public sealed class GetNotificacionesDatosQueryHandler : IQueryHandler<GetNotificacionesDatosQuery, NotificacionesDatosDto>
{
    private const int DiasPrevisionSaldo = 30;
    private const int MesesHistorialSubidas = 6;

    private readonly IDashboardRepository _dashboardRepository;
    private readonly IPresupuestoCategoriaRepository _presupuestoRepository;

    public GetNotificacionesDatosQueryHandler(IDashboardRepository dashboardRepository, IPresupuestoCategoriaRepository presupuestoRepository)
    {
        _dashboardRepository = dashboardRepository;
        _presupuestoRepository = presupuestoRepository;
    }

    public async Task<Result<NotificacionesDatosDto>> Handle(GetNotificacionesDatosQuery request, CancellationToken cancellationToken)
    {
        var hoy = request.Hoy.Date;
        var u = request.UsuarioId;
        try
        {
            var cuentasTask = _dashboardRepository.GetCuentasSaldoAsync(u, cancellationToken);
            var programadosTask = _dashboardRepository.GetProgramadosConCuentaAsync(u, cancellationToken);
            var gastosMesTask = _dashboardRepository.GetGastosCategoriaMesesAsync(u, hoy, 0, cancellationToken);
            var gastosTask = _dashboardRepository.GetGastosConceptoAsync(u, new DateTime(hoy.Year, hoy.Month, 1).AddMonths(-(MesesHistorialSubidas - 1)), hoy, cancellationToken);
            var presupuestosTask = _presupuestoRepository.GetByUsuarioAsync(u, cancellationToken);
            await Task.WhenAll(cuentasTask, programadosTask, gastosMesTask, gastosTask, presupuestosTask);

            var programados = await programadosTask;
            var finManana = hoy.AddDays(2).AddSeconds(-1);
            var cargos = programados
                .Where(p => p.Tipo == "gasto")
                .SelectMany(p => OcurrenciasProgramado.EnRango(p.FechaEjecucion, p.Frecuencia, hoy.AddSeconds(-1), finManana)
                    .Where(fecha => p.Cumplidas?.Contains(fecha.ToString("yyyy-MM-dd")) != true)
                    .Select(fecha => new MovimientoProgramadoDto { Fecha = fecha, Tipo = "gasto", Concepto = p.Concepto, Importe = p.Importe }))
                .OrderBy(m => m.Fecha)
                .ToList();

            return Result.Success(new NotificacionesDatosDto
            {
                Presupuestos = (await presupuestosTask).ToList(),
                GastadoMes = (await gastosMesTask)
                    .Where(g => g.MesCompleto != 0)
                    .Select(g => new GastadoCategoriaDto { CategoriaId = g.CategoriaId, CategoriaNombre = g.CategoriaNombre, Gastado = g.MesCompleto })
                    .ToList(),
                Cargos = cargos,
                Saldos = AvisosCalculo.CuentasEnNegativo(await cuentasTask, programados, DiasPrevisionSaldo, hoy),
                Subidas = AvisosCalculo.SubidasDePrecio(await gastosTask, hoy)
            });
        }
        catch (Exception ex)
        {
            return Result.Failure<NotificacionesDatosDto>(Error.Failure("Notificaciones.Error", "Error al calcular los avisos", ex.Message));
        }
    }
}

/// <summary>Cálculos de los avisos (mismos criterios que tenía el cliente).</summary>
public static class AvisosCalculo
{
    private const int CobrosPreviosMinimos = 2;
    private const decimal EstabilidadPrevia = 0.05m;
    private const decimal SubidaMinimaRelativa = 0.03m;
    private const decimal SubidaMinimaEuros = 0.5m;
    private const int DiasVigenciaSubida = 60;

    /// <summary>
    /// Proyecta el saldo de cada cuenta día a día con lo programado activo (los ingresos con interés anual se
    /// calculan sobre el saldo previsto ese día) y devuelve las que bajan de cero en el horizonte.
    /// </summary>
    public static List<SaldoNegativoDto> CuentasEnNegativo(IReadOnlyList<CuentaSaldoFila> cuentas, IReadOnlyList<ProgramadoCuentaFila> programados, int dias, DateTime hoy) =>
        Proyectar(cuentas, programados, dias, hoy)
            .Where(p => p.FechaNegativo is not null)
            .Select(p => new SaldoNegativoDto { CuentaId = p.CuentaId, Nombre = p.Nombre, SaldoActual = p.SaldoActual, Minimo = p.SaldoMinimo, PrimerNegativo = p.FechaNegativo!.Value })
            .ToList();

    /// <summary>
    /// Saldo previsto de cada cuenta durante <paramref name="dias"/> días (hoy es el día 0): programados en su fecha y,
    /// si se indica, un gasto variable diario por cuenta a partir de mañana.
    /// </summary>
    public static List<PrevisionCuentaDto> Proyectar(IReadOnlyList<CuentaSaldoFila> cuentas, IReadOnlyList<ProgramadoCuentaFila> programados, int dias, DateTime hoy,
        IReadOnlyDictionary<Guid, decimal>? gastoDiario = null)
    {
        hoy = hoy.Date;
        var desde = hoy.AddSeconds(-1);
        var hasta = hoy.AddDays(dias + 1).AddSeconds(-1);
        var deltas = cuentas.ToDictionary(c => c.Id, _ => new decimal[dias + 1]);
        var intereses = new List<(Guid CuentaId, int Dia, decimal Tasa)>();

        void Sumar(Guid cuentaId, DateTime fecha, decimal importe)
        {
            var dia = (fecha.Date - hoy).Days;
            if (deltas.TryGetValue(cuentaId, out var d) && dia >= 0 && dia <= dias) d[dia] += importe;
        }

        foreach (var p in programados)
        {
            foreach (var fecha in OcurrenciasProgramado.EnRango(p.FechaEjecucion, p.Frecuencia, desde, hasta))
            {
                if (p.Cumplidas?.Contains(fecha.ToString("yyyy-MM-dd")) == true) continue;
                switch (p.Tipo)
                {
                    case "gasto":
                        Sumar(p.CuentaId, fecha, -p.Importe);
                        break;
                    case "ingreso" when p.InteresAnual is > 0:
                        intereses.Add((p.CuentaId, (fecha.Date - hoy).Days, p.InteresAnual.Value / 100m * FraccionAnio(p.Frecuencia)));
                        break;
                    case "ingreso":
                        Sumar(p.CuentaId, fecha, p.Importe);
                        break;
                    case "traspaso":
                        Sumar(p.CuentaId, fecha, -p.Importe);
                        if (p.CuentaDestinoId is { } destino) Sumar(destino, fecha, p.Importe);
                        break;
                }
            }
        }

        var resultado = new List<PrevisionCuentaDto>();
        foreach (var cuenta in cuentas)
        {
            var porDia = gastoDiario?.GetValueOrDefault(cuenta.Id) ?? 0;
            var saldo = cuenta.Saldo;
            var minimo = decimal.MaxValue;
            var fechaMinimo = hoy;
            var primerNegativo = -1;
            decimal entradas = 0, salidas = 0;
            for (var d = 0; d <= dias; d++)
            {
                var delta = deltas[cuenta.Id][d];
                if (delta > 0) entradas += delta; else salidas -= delta;
                saldo += delta - (d > 0 ? porDia : 0);
                foreach (var interes in intereses.Where(x => x.CuentaId == cuenta.Id && x.Dia == d))
                {
                    var importe = Math.Max(0, Redondear(saldo * interes.Tasa));
                    saldo += importe;
                    entradas += importe;
                }
                var cierre = Redondear(saldo);
                if (cierre < minimo) (minimo, fechaMinimo) = (cierre, hoy.AddDays(d));
                if (primerNegativo < 0 && cierre < 0) primerNegativo = d;
            }
            resultado.Add(new PrevisionCuentaDto
            {
                CuentaId = cuenta.Id,
                Nombre = cuenta.Nombre,
                SaldoActual = cuenta.Saldo,
                SaldoPrevisto = Redondear(saldo),
                SaldoMinimo = minimo,
                FechaMinimo = fechaMinimo,
                FechaNegativo = primerNegativo >= 0 ? hoy.AddDays(primerNegativo) : null,
                Entradas = Redondear(entradas),
                Salidas = Redondear(salidas),
                GastoVariable = Redondear(porDia * dias)
            });
        }
        return resultado;
    }

    /// <summary>
    /// Suscripciones y recibos que han subido: un concepto que se cobra una vez al mes, con importe estable
    /// en los cobros anteriores (±5 %), cuyo último cobro (de los últimos 60 días) supera esa referencia
    /// en al menos un 3 % y 0,50 €.
    /// </summary>
    public static List<SubidaPrecioDto> SubidasDePrecio(IReadOnlyList<GastoConceptoFila> gastos, DateTime hoy)
    {
        var limite = hoy.Date.AddDays(-DiasVigenciaSubida);
        var subidas = new List<SubidaPrecioDto>();
        foreach (var grupo in gastos.GroupBy(g => g.ConceptoId))
        {
            var lista = grupo.OrderBy(g => g.Fecha).ToList();
            var meses = lista.Select(g => (g.Fecha.Year, g.Fecha.Month)).Distinct().Count();
            // Patrón mensual: como mucho un cargo por mes (se tolera uno de más).
            if (meses < CobrosPreviosMinimos + 1 || lista.Count > meses + 1) continue;

            var ultimo = lista[^1];
            if (ultimo.Fecha.Date < limite) continue;

            var previos = lista.Take(lista.Count - 1).Select(g => g.Importe).ToList();
            var referencia = Mediana(previos);
            if (referencia <= 0 || previos.Any(i => Math.Abs(i - referencia) > referencia * EstabilidadPrevia)) continue;

            var diferencia = ultimo.Importe - referencia;
            if (diferencia < SubidaMinimaEuros || diferencia / referencia < SubidaMinimaRelativa) continue;

            subidas.Add(new SubidaPrecioDto
            {
                // Mismo formato que usaba el cliente, para conservar el estado de leída de los avisos.
                Clave = $"{grupo.Key}:{ultimo.Importe.ToString("0.00", CultureInfo.InvariantCulture)}",
                ConceptoNombre = ultimo.ConceptoNombre,
                ImporteAnterior = Redondear(referencia),
                ImporteNuevo = Redondear(ultimo.Importe),
                Variacion = diferencia / referencia
            });
        }
        return subidas.OrderByDescending(s => s.ImporteNuevo - s.ImporteAnterior).ToList();
    }

    private static decimal FraccionAnio(string frecuencia) => (frecuencia ?? string.Empty).ToUpperInvariant() switch
    {
        "DIARIO" => 1m / 365,
        "SEMANAL" => 7m / 365,
        "ANUAL" => 1m,
        _ => 1m / 12
    };

    private static decimal Redondear(decimal valor) => Math.Round(valor, 2, MidpointRounding.AwayFromZero);

    private static decimal Mediana(List<decimal> valores)
    {
        var v = valores.OrderBy(x => x).ToList();
        var m = v.Count / 2;
        return v.Count % 2 == 1 ? v[m] : (v[m - 1] + v[m]) / 2;
    }
}
