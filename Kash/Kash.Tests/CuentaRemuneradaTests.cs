using Kash.Domain;
using Xunit;

namespace Kash.Tests;

public class CuentaRemuneradaTests
{
    [Theory]
    [InlineData(10000, 2.25, "Mensual", 18.75)]
    [InlineData(10000, 2.25, "ANUAL", 225)]
    [InlineData(10000, 2.6, "Semanal", 5)]
    [InlineData(1234.56, 3, "Diario", 0.10)]
    [InlineData(0, 2.25, "Mensual", 0)]
    [InlineData(-500, 2.25, "Mensual", 0)]
    public void CalcularInteres_sobre_el_saldo_segun_frecuencia(decimal saldo, decimal tae, string frecuencia, decimal esperado)
    {
        Assert.Equal(esperado, IngresoProgramado.CalcularInteres(saldo, tae, frecuencia));
    }
}
