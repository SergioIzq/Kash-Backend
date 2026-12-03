using Kash.Application.Features.Notificaciones;
using Kash.Application.Interfaces;
using Kash.Shared.Application.Dtos;

namespace Kash.Application.Features.Dashboard.Queries;

/// <summary>
/// Saldo previsto de cada cuenta en los próximos 30 días: la misma proyección de programados que los avisos de la
/// campana (AvisosCalculo.Proyectar, con traspasos e intereses) más el gasto variable repartido por igual cada día.
/// Gasto variable = media mensual de gastos de la cuenta en los últimos meses − la parte que ya son gastos programados.
/// ponytail: ingresos no programados no cuentan (previsión prudente) y el gasto variable se reparte lineal;
/// si se queda corto, ponderar por los días del mes en que se suele gastar.
/// </summary>
public static class PrevisionSaldo
{
    public const int Dias = 30;

    public static List<PrevisionCuentaDto> Calcular(
        IReadOnlyList<CuentaResumenDto> cuentas,
        IReadOnlyList<ProgramadoCuentaFila> programados,
        IReadOnlyList<GastoCuentaFila> gastos,
        DateTime hoy,
        int mesesMedia)
    {
        var inicioMes = new DateTime(hoy.Year, hoy.Month, 1);
        var gastoDiario = new Dictionary<Guid, decimal>();
        foreach (var gasto in gastos)
        {
            // Si el primer gasto es reciente, se divide entre los meses que de verdad hay (mínimo 1).
            var meses = Math.Clamp((inicioMes.Year - gasto.Primera.Year) * 12 + inicioMes.Month - gasto.Primera.Month, 1, mesesMedia);
            var programadoMensual = programados
                .Where(p => p.Tipo == "gasto" && p.CuentaId == gasto.CuentaId && !GetDashboardCompletoQueryHandler.EsCategoriaInversion(p.CategoriaNombre))
                .Sum(p => p.Importe * VecesAlMes(p.Frecuencia));
            gastoDiario[gasto.CuentaId] = Math.Max(0, gasto.Total / meses - programadoMensual) * 12 / 365;
        }

        var saldos = cuentas.Select(c => new CuentaSaldoFila { Id = c.Id, Nombre = c.Nombre, Saldo = c.Saldo }).ToList();
        return AvisosCalculo.Proyectar(saldos, programados, Dias, hoy, gastoDiario);
    }

    private static decimal VecesAlMes(string frecuencia) => (frecuencia ?? string.Empty).ToUpperInvariant() switch
    {
        "DIARIO" => 365m / 12,
        "SEMANAL" => 52m / 12,
        "ANUAL" => 1m / 12,
        _ => 1m
    };
}
