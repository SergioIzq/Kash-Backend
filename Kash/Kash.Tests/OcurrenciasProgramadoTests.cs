using Kash.Application.Features.Dashboard.Queries;
using Xunit;

namespace Kash.Tests;

public class OcurrenciasProgramadoTests
{
    private static List<DateTime> Ocurrencias(DateTime ancla, string frecuencia, DateTime desde, DateTime hasta) =>
        OcurrenciasProgramado.EnRango(ancla, frecuencia, desde, hasta).ToList();

    [Fact]
    public void Mensual_del_31_cae_en_el_ultimo_dia_de_los_meses_cortos()
    {
        var fechas = Ocurrencias(new DateTime(2026, 1, 31), "MENSUAL", new DateTime(2026, 1, 1), new DateTime(2026, 4, 30));
        Assert.Equal(new[] { new DateTime(2026, 1, 31), new DateTime(2026, 2, 28), new DateTime(2026, 3, 31), new DateTime(2026, 4, 30) }, fechas);
    }

    [Fact]
    public void Una_fecha_de_ejecucion_pasada_avanza_hasta_el_rango()
    {
        var fechas = Ocurrencias(new DateTime(2026, 11, 3), "SEMANAL", new DateTime(2026, 12, 1), new DateTime(2026, 12, 15, 23, 59, 59));
        Assert.Equal(new[] { new DateTime(2026, 12, 8), new DateTime(2026, 12, 15) }, fechas);
    }

    [Fact]
    public void El_rango_excluye_desde_e_incluye_hasta()
    {
        var fechas = Ocurrencias(new DateTime(2026, 12, 1), "DIARIO", new DateTime(2026, 12, 1), new DateTime(2026, 12, 3));
        Assert.Equal(new[] { new DateTime(2026, 12, 2), new DateTime(2026, 12, 3) }, fechas);
    }

    [Fact]
    public void Anual_fuera_de_rango_no_devuelve_nada()
    {
        Assert.Empty(Ocurrencias(new DateTime(2027, 3, 1), "ANUAL", new DateTime(2026, 12, 1), new DateTime(2026, 12, 31)));
    }
}
