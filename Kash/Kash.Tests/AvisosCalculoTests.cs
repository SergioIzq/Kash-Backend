using Kash.Application.Features.Notificaciones;
using Kash.Application.Interfaces;
using Xunit;

namespace Kash.Tests;

public class AvisosCalculoTests
{
    private static readonly DateTime Hoy = new(2026, 12, 2);
    private static readonly Guid Cuenta = Guid.NewGuid();
    private static readonly Guid Ahorro = Guid.NewGuid();

    [Fact]
    public void Cuenta_que_baja_de_cero_con_lo_programado_avisa_del_primer_dia()
    {
        var cuentas = new[] { new CuentaSaldoFila { Id = Cuenta, Nombre = "Nómina", Saldo = 100 } };
        var programados = new[]
        {
            new ProgramadoCuentaFila { Tipo = "gasto", CuentaId = Cuenta, FechaEjecucion = new DateTime(2026, 12, 5), Frecuencia = "MENSUAL", Importe = 80 },
            new ProgramadoCuentaFila { Tipo = "gasto", CuentaId = Cuenta, FechaEjecucion = new DateTime(2026, 12, 10), Frecuencia = "MENSUAL", Importe = 50 }
        };

        var saldo = Assert.Single(AvisosCalculo.CuentasEnNegativo(cuentas, programados, 30, Hoy));
        Assert.Equal(new DateTime(2026, 12, 10), saldo.PrimerNegativo);
        Assert.Equal(-30m, saldo.Minimo);
    }

    [Fact]
    public void Una_ocurrencia_ya_cumplida_por_el_banco_no_se_proyecta()
    {
        var cuentas = new[] { new CuentaSaldoFila { Id = Cuenta, Nombre = "Nómina", Saldo = 100 } };
        var programados = new[]
        {
            new ProgramadoCuentaFila { Tipo = "gasto", CuentaId = Cuenta, FechaEjecucion = new DateTime(2026, 12, 10), Frecuencia = "MENSUAL", Importe = 150, Cumplidas = "2026-12-10" }
        };

        Assert.Empty(AvisosCalculo.CuentasEnNegativo(cuentas, programados, 20, Hoy));
    }

    [Fact]
    public void Un_traspaso_saca_de_una_cuenta_y_mete_en_la_otra()
    {
        var cuentas = new[]
        {
            new CuentaSaldoFila { Id = Cuenta, Nombre = "Nómina", Saldo = 100 },
            new CuentaSaldoFila { Id = Ahorro, Nombre = "Ahorro", Saldo = 0 }
        };
        var programados = new[]
        {
            new ProgramadoCuentaFila { Tipo = "traspaso", CuentaId = Cuenta, CuentaDestinoId = Ahorro, FechaEjecucion = new DateTime(2026, 12, 3), Frecuencia = "MENSUAL", Importe = 150 }
        };

        var saldo = Assert.Single(AvisosCalculo.CuentasEnNegativo(cuentas, programados, 30, Hoy));
        Assert.Equal(Cuenta, saldo.CuentaId);
        Assert.Equal(new DateTime(2026, 12, 3), saldo.PrimerNegativo);
    }

    [Fact]
    public void Sin_bajar_de_cero_no_hay_aviso()
    {
        var cuentas = new[] { new CuentaSaldoFila { Id = Cuenta, Nombre = "Nómina", Saldo = 1000 } };
        var programados = new[] { new ProgramadoCuentaFila { Tipo = "gasto", CuentaId = Cuenta, FechaEjecucion = new DateTime(2026, 12, 5), Frecuencia = "SEMANAL", Importe = 50 } };
        Assert.Empty(AvisosCalculo.CuentasEnNegativo(cuentas, programados, 30, Hoy));
    }

    [Fact]
    public void Suscripcion_mensual_estable_que_sube_se_detecta()
    {
        var concepto = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var gastos = new[] { 9.99m, 9.99m, 9.99m, 12.99m }
            .Select((importe, i) => new GastoConceptoFila { ConceptoId = concepto, ConceptoNombre = "Streaming", Fecha = new DateTime(2026, 9 + i, 1), Importe = importe })
            .ToList();

        var subida = Assert.Single(AvisosCalculo.SubidasDePrecio(gastos, Hoy));
        Assert.Equal("11111111-2222-3333-4444-555555555555:12.99", subida.Clave);
        Assert.Equal(9.99m, subida.ImporteAnterior);
        Assert.Equal(12.99m, subida.ImporteNuevo);
    }

    [Fact]
    public void Compras_frecuentes_o_de_importe_variable_no_son_subidas()
    {
        var concepto = Guid.NewGuid();
        var variables = new[] { 20m, 35m, 18m, 50m }
            .Select((importe, i) => new GastoConceptoFila { ConceptoId = concepto, ConceptoNombre = "Súper", Fecha = new DateTime(2026, 9 + i, 1), Importe = importe })
            .ToList();
        Assert.Empty(AvisosCalculo.SubidasDePrecio(variables, Hoy));
    }
}
