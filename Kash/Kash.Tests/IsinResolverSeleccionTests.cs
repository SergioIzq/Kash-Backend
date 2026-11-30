using System.Text.Json;
using Kash.Infrastructure.Services;
using Xunit;

namespace Kash.Tests;

/// <summary>
/// Elección del ticker de Yahoo para un ISIN importado. Los JSON son respuestas reales (recortadas) de
/// /v1/finance/search: por ISIN casi nunca sale Xetra, por nombre sí.
/// </summary>
public sealed class IsinResolverSeleccionTests
{
    private static IReadOnlyList<CotizacionBusqueda> Leer(string json) =>
        SeleccionTicker.LeerResultados(JsonDocument.Parse(json).RootElement);

    // IE00B4ND3602 (iShares Physical Gold ETC): por ISIN solo aparece el OTC de EE. UU.
    private const string OroPorIsin = """
        {"quotes":[{"exchange":"PNK","quoteType":"ETF","symbol":"PHYMF","longname":"iShares Physical Metals plc - iShares Physical Gold ETC"}]}
        """;

    private const string OroPorNombreCorto = """
        {"quotes":[
          {"exchange":"LSE","symbol":"IGLN.L","longname":"iShares Physical Gold ETC"},
          {"exchange":"LSE","symbol":"SGLN.L","longname":"iShares Physical Gold ETC"},
          {"exchange":"GER","symbol":"PPFB.DE","longname":"iShares Physical Gold ETC"},
          {"exchange":"PNK","symbol":"PHYMF","longname":"iShares Physical Metals plc - iShares Physical Gold ETC"},
          {"exchange":"STU","symbol":"PPFB.SG"}
        ]}
        """;

    // IE00BK5BR626 (Vanguard FTSE All-World High Dividend Yield Acc)
    private const string VanguardPorIsin = """
        {"quotes":[
          {"exchange":"LSE","symbol":"VHYA.L","longname":"Vanguard FTSE All-World High Dividend Yield UCITS ETF USD Accumulation"},
          {"exchange":"STU","symbol":"IE00BK5BR626.SG"}
        ]}
        """;

    private const string VanguardPorNombre = """
        {"quotes":[
          {"exchange":"GER","symbol":"VGWE.DE","longname":"Vanguard FTSE All-World High Dividend Yield UCITS ETF USD Accumulation"},
          {"exchange":"LSE","symbol":"VHYA.L","longname":"Vanguard FTSE All-World High Dividend Yield UCITS ETF USD Accumulation"}
        ]}
        """;

    [Fact]
    public void Por_isin_sin_Xetra_no_elige_nada_en_Xetra()
    {
        Assert.Null(SeleccionTicker.ElegirXetra(Leer(OroPorIsin), nombre: null));
        Assert.Null(SeleccionTicker.ElegirXetra(Leer(VanguardPorIsin), nombre: null));
    }

    [Fact]
    public void Si_la_busqueda_por_isin_ya_trae_Xetra_se_usa()
    {
        var resultados = Leer("""{"quotes":[{"exchange":"LSE","symbol":"CSPX.L"},{"exchange":"GER","symbol":"SXR8.DE"}]}""");
        Assert.Equal("SXR8.DE", SeleccionTicker.ElegirXetra(resultados, nombre: null));
    }

    [Fact]
    public void Busca_por_el_nombre_completo_y_sin_el_emisor_delante()
    {
        Assert.Equal(
            ["iShares Physical Metals plc - iShares Physical Gold ETC", "iShares Physical Gold ETC"],
            SeleccionTicker.NombresABuscar(Leer(OroPorIsin)));
        Assert.Equal(
            ["Vanguard FTSE All-World High Dividend Yield UCITS ETF USD Accumulation"],
            SeleccionTicker.NombresABuscar(Leer(VanguardPorIsin)));
    }

    [Fact]
    public void Por_nombre_elige_Xetra_con_el_mismo_nombre()
    {
        Assert.Equal("PPFB.DE", SeleccionTicker.ElegirXetra(Leer(OroPorNombreCorto), "iShares Physical Gold ETC"));
        Assert.Equal("VGWE.DE", SeleccionTicker.ElegirXetra(Leer(VanguardPorNombre),
            "Vanguard FTSE All-World High Dividend Yield UCITS ETF USD Accumulation"));
    }

    [Fact]
    public void Por_nombre_no_acepta_otra_clase_del_mismo_fondo()
    {
        // Buscando la clase Acc, Yahoo también devuelve la Dist en Xetra: no debe colarse.
        var resultados = Leer("""
            {"quotes":[
              {"exchange":"GER","symbol":"VGWL.DE","longname":"Vanguard FTSE All-World High Dividend Yield UCITS ETF USD Distributing"},
              {"exchange":"LSE","symbol":"VHYA.L","longname":"Vanguard FTSE All-World High Dividend Yield UCITS ETF USD Accumulation"}
            ]}
            """);
        Assert.Null(SeleccionTicker.ElegirXetra(resultados, "Vanguard FTSE All-World High Dividend Yield UCITS ETF USD Accumulation"));
    }

    [Fact]
    public void Sin_Xetra_deja_el_OTC_para_el_final()
    {
        var resultados = Leer("""
            {"quotes":[
              {"exchange":"PNK","symbol":"PHYMF","longname":"iShares Physical Metals plc - iShares Physical Gold ETC"},
              {"exchange":"LSE","symbol":"IGLN.L","longname":"iShares Physical Gold ETC"}
            ]}
            """);
        Assert.Equal("IGLN.L", SeleccionTicker.ElegirAlternativa(resultados));
    }

    [Fact]
    public void Sin_Xetra_mantiene_el_criterio_anterior()
    {
        Assert.Equal("ABC.F", SeleccionTicker.ElegirAlternativa(Leer("""{"quotes":[{"symbol":"ABC.L"},{"symbol":"ABC.F"}]}""")));
        Assert.Equal("ABC.PA", SeleccionTicker.ElegirAlternativa(Leer("""{"quotes":[{"symbol":"ABC.L","currency":"GBp"},{"symbol":"ABC.PA","currency":"EUR"}]}""")));
        Assert.Equal("PHYMF", SeleccionTicker.ElegirAlternativa(Leer(OroPorIsin)));
    }
}
