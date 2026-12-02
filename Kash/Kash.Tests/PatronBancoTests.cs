using Kash.Application.Features.Banca;
using Xunit;

namespace Kash.Tests;

public class PatronBancoTests
{
    [Theory]
    [InlineData("MERCADONA · COMPRA TARJ. 1234", "MERCADONA", "MERCADONA")]
    [InlineData("***** · BIZUM // OTROS // ENVIADO: Sin concepto", "BIZUM // OTROS // ENVIADO", null)]
    [InlineData("RECIBO NETFLIX.COM 0012345", "RECIBO NETFLIX.COM", null)]
    [InlineData("AMZN Mktp ES*2K3HX", "AMZN Mktp ES", null)]
    [InlineData("123456", null, null)]
    public void Sugiere_un_patron_estable_y_saca_la_contraparte(string descripcion, string? patron, string? contraparte)
    {
        Assert.Equal(patron, PatronBanco.Sugerido(descripcion));
        Assert.Equal(contraparte, PatronBanco.Contraparte(descripcion));
        // Las reglas buscan "contiene": el patrón tiene que estar tal cual en la descripción.
        if (patron is not null) Assert.Contains(patron, descripcion);
    }

    private static readonly Guid Bbva = Guid.NewGuid(), Trade = Guid.NewGuid(), Ahorro = Guid.NewGuid();
    private static readonly Dictionary<Guid, string> Cuentas = new()
    {
        [Bbva] = "BBVA", [Trade] = "Efectivo Trade Republic", [Ahorro] = "Cuenta ahorro"
    };

    [Theory]
    [InlineData("TRANSFERENCIA REALIZADA · TRADE REPUBLIC BANK GMBH", true)]
    [InlineData("TRASPASO A CUENTA AHORRO", false)]   // "cuenta" y "ahorro" son genéricas: no distinguen
    [InlineData("COMPRA MERCADONA", false)]
    public void Detecta_la_otra_cuenta_por_su_nombre(string descripcion, bool esTrade)
    {
        Assert.Equal(esTrade ? Trade : null, PatronBanco.CuentaMencionada(descripcion, Bbva, Cuentas));
    }

    [Fact]
    public void No_propone_la_propia_cuenta()
    {
        Assert.Null(PatronBanco.CuentaMencionada("BBVA · COMISION", Bbva, Cuentas));
    }

    [Theory]
    [InlineData("5411", "Alimentación")]
    [InlineData("5812", "Restaurantes")]
    [InlineData("5541", null)] // el usuario no tiene ninguna categoría de combustible o transporte
    [InlineData("9999", null)]
    [InlineData(null, null)]
    public void Propone_por_MCC_solo_categorias_que_el_usuario_tiene(string? mcc, string? esperada)
    {
        var suyas = new Dictionary<string, string> { ["alimentación"] = "Alimentación", ["restaurantes"] = "Restaurantes" };

        Assert.Equal(esperada, CategoriaMcc.Proponer(mcc, suyas));
    }
}
