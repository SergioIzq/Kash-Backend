using Kash.Application.Features.Dashboard.Queries;
using Kash.Application.Interfaces;
using Kash.Shared.Application.Dtos;
using Xunit;

namespace Kash.Tests;

public class PrevisionSaldoTests
{
    private static readonly DateTime Hoy = new(2026, 12, 2);

    [Fact]
    public void Programados_mas_gasto_variable_sin_contar_dos_veces_lo_programado()
    {
        var nomina = Guid.NewGuid();
        var justa = Guid.NewGuid();
        var cuentas = new[]
        {
            new CuentaResumenDto { Id = nomina, Nombre = "Nómina", Saldo = 1000 },
            new CuentaResumenDto { Id = justa, Nombre = "Justa", Saldo = 400 }
        };
        var programados = new[] { nomina, justa }
            .Select(c => new ProgramadoCuentaFila { Tipo = "gasto", CuentaId = c, FechaEjecucion = new DateTime(2026, 12, 5), Frecuencia = "Mensual", Importe = 300 })
            .ToList();
        // 3 meses con 2400 € de gasto (800/mes); 300 de ellos son el programado → 500/mes de gasto variable.
        var gastos = new[] { nomina, justa }.Select(c => new GastoCuentaFila { CuentaId = c, Total = 2400, Primera = new DateTime(2026, 9, 1) }).ToList();

        var prevision = PrevisionSaldo.Calcular(cuentas, programados, gastos, Hoy, 3);

        var n = prevision.Single(p => p.CuentaId == nomina);
        Assert.Equal(493.15m, n.GastoVariable);          // 500 * 12 / 365 * 30
        Assert.Equal(300m, n.Salidas);
        Assert.Equal(206.85m, n.SaldoPrevisto);          // 1000 - 300 - 493,15
        Assert.Null(n.FechaNegativo);

        var j = prevision.Single(p => p.CuentaId == justa);
        Assert.NotNull(j.FechaNegativo);                 // 400 - 300 el día 5 y luego ~16 €/día
        Assert.True(j.FechaNegativo > new DateTime(2026, 12, 5));
        Assert.Equal(j.FechaMinimo, new DateTime(2027, 1, 1));
    }

    [Fact]
    public void Con_un_solo_mes_de_historial_no_divide_entre_tres()
    {
        var cuenta = Guid.NewGuid();
        var gastos = new[] { new GastoCuentaFila { CuentaId = cuenta, Total = 365, Primera = new DateTime(2026, 11, 10) } };

        var p = Assert.Single(PrevisionSaldo.Calcular([new CuentaResumenDto { Id = cuenta, Nombre = "C", Saldo = 0 }], [], gastos, Hoy, 3));

        Assert.Equal(360m, p.GastoVariable);              // 365 €/mes → 12 €/día → 360 en 30 días
    }
}
