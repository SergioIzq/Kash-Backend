using System.Text;
using Kash.Application.Features.Inversiones.Commands.Import.Parsers;
using Kash.Application.Interfaces;
using Xunit;

namespace Kash.Tests;

/// <summary>Importación de inversiones desde el CSV de Trade Republic.</summary>
public sealed class TradeRepublicCsvParserTests
{
    private static readonly TradeRepublicCsvParser Parser = new(new IsinComoTicker());

    [Fact]
    public async Task Exportacion_actual_en_ingles_con_punto_decimal_importa_solo_las_compras()
    {
        // Formato de "Exportación de transacción" (cabeceras en minúsculas, ISIN en "symbol", punto decimal).
        const string csv = """
            "datetime","date","account_type","category","type","asset_class","name","symbol","shares","price","amount","fee","tax","currency","original_amount","original_currency","fx_rate","description","transaction_id","counterparty_name","counterparty_iban","payment_reference","mcc_code"
            "2026-02-03T09:19:30.958744Z","2026-02-03","DEFAULT","CASH","TRANSFER_INBOUND","","","","","","1000.000000","","","EUR","","","","Incoming transfer","id-1","","","",""
            "2026-02-16T09:41:55.114Z","2026-02-16","DEFAULT","TRADING","BUY","FUND","Physical Gold USD (Acc)","IE00B4ND3602","1.5855590000","81.9900000000","-130.00","","","EUR","","","","Savings plan execution IE00B4ND3602 iShares Physical Gold ETC, quantity: 1.585559","id-2","","","",""
            "2026-02-16T14:52:28.456Z","2026-02-16","DEFAULT","TRADING","BUY","FUND","Core S&P 500 USD (Acc)","IE00B5BMR087","2.7331240000","618.3400000000","-1690.00","","","EUR","","","","Savings plan execution IE00B5BMR087 iShares VII plc - iShares Core S&P 500 UCITS ETF USD (Acc), quantity: 2.733124","id-3","","","",""
            "2026-03-01T11:25:04.666215Z","2026-03-01","DEFAULT","CASH","INTEREST_PAYMENT","","","","","","12.440000","","-2.36","EUR","","","","Interest payment","id-4","","","",""
            """;

        var resultado = await Parser.ParseAsync(Encoding.UTF8.GetBytes(csv));

        Assert.Empty(resultado.Errores);
        Assert.Collection(resultado.Rows,
            oro =>
            {
                Assert.Equal(("Physical Gold USD (Acc)", "IE00B4ND3602", 1.5855590000m, 81.99m, "EUR", new DateOnly(2026, 2, 16)),
                    (oro.Nombre, oro.Ticker, oro.Cantidad, oro.PrecioCompra, oro.Moneda, oro.FechaCompra));
                Assert.Equal("etf", oro.Tipo);
            },
            sp500 => Assert.Equal((2.7331240000m, 618.34m), (sp500.Cantidad, sp500.PrecioCompra)));
    }

    [Fact]
    public async Task Formato_europeo_con_punto_y_coma_sigue_funcionando()
    {
        const string csv = """
            Fecha;Tipo;ISIN;Nombre;Cantidad;Precio;Divisa
            16.02.2026;Compra;IE00B5BMR087;iShares Core S&P 500 UCITS ETF;2,733124;1.618,34;EUR
            16.02.2026;Dividendo;IE00B5BMR087;iShares Core S&P 500 UCITS ETF;;;EUR
            """;

        var resultado = await Parser.ParseAsync(Encoding.UTF8.GetBytes(csv));

        Assert.Empty(resultado.Errores);
        var fila = Assert.Single(resultado.Rows);
        Assert.Equal((2.733124m, 1618.34m, new DateOnly(2026, 2, 16)), (fila.Cantidad, fila.PrecioCompra, fila.FechaCompra));
    }

    private sealed class IsinComoTicker : IIsinResolverService
    {
        public Task<string> ResolveAsync(string isin, CancellationToken cancellationToken = default) => Task.FromResult(isin);
    }
}
