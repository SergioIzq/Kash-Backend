using ClosedXML.Excel;
using Kash.Application.Features.Movimientos.Commands.Import.Models;
using Kash.Application.Features.Movimientos.Commands.Import.Parsers;
using Xunit;

namespace Kash.Tests;

/// <summary>
/// Extracto de CaixaBank en Excel. El .xlsx se genera aquí con la cabecera que documenta beancount-caixabank
/// (no hay un export real en el repo); el .xls antiguo lo lee la misma librería pero no se prueba.
/// </summary>
public sealed class ExtractoExcelTests
{
    // Mapeo de otro banco a propósito: la cabecera de CaixaBank se detecta sola.
    private static readonly ColumnMapping MapeoCualquiera = new()
    {
        FechaColumn = "Date",
        ConceptoColumn = "Description",
        ImporteColumn = "Amount",
        CuentaNombre = "CaixaBank"
    };

    [Fact]
    public async Task Extracto_CaixaBank_xlsx_con_filas_de_titulo_fechas_y_numeros_reales()
    {
        var excel = CrearExcel(hoja =>
        {
            hoja.Cell("A1").Value = "Movimientos de la cuenta ES12 2100 **** **** 1234";
            hoja.Cell("A2").Value = "Fecha de consulta: 30/11/2026";
            Fila(hoja, 4, "Fecha", "Fecha valor", "Movimiento", "Más datos", "Importe", "Saldo");
            Fila(hoja, 5, new DateTime(2026, 11, 28), new DateTime(2026, 11, 28), "COMPRA TARJ. 5402XXXXXXXX1234", "MERCADONA VALENCIA", -23.45, 976.55);
            Fila(hoja, 6, new DateTime(2026, 11, 27), new DateTime(2026, 11, 27), "TRANSFERENCIA", "NOMINA EMPRESA SL", 1500, 1000);
            Fila(hoja, 7, "26/11/2026", "26/11/2026", "RECIBO", "", "-1.234,56", "-500,00"); // celdas de texto
        });

        var resultado = await new GenericBankExcelParser().ParseAsync(excel, MapeoCualquiera);

        Assert.Empty(resultado.Errores);
        Assert.Equal(
        [
            new MovimientoImportDto(new DateTime(2026, 11, 28), "COMPRA TARJ. 5402XXXXXXXX1234 · MERCADONA VALENCIA", 23.45m, TipoMovimiento.Gasto),
            new MovimientoImportDto(new DateTime(2026, 11, 27), "TRANSFERENCIA · NOMINA EMPRESA SL", 1500m, TipoMovimiento.Ingreso),
            new MovimientoImportDto(new DateTime(2026, 11, 26), "RECIBO", 1234.56m, TipoMovimiento.Gasto),
        ], resultado.Filas);
    }

    [Fact]
    public async Task Excel_de_otro_banco_usa_el_mapeo_del_usuario()
    {
        var excel = CrearExcel(hoja =>
        {
            Fila(hoja, 1, "Date", "Description", "Amount");
            Fila(hoja, 2, new DateTime(2026, 11, 1), "SPOTIFY", -9.99);
        });

        var resultado = await new GenericBankExcelParser().ParseAsync(excel, MapeoCualquiera);

        Assert.Equal([new MovimientoImportDto(new DateTime(2026, 11, 1), "SPOTIFY", 9.99m, TipoMovimiento.Gasto)], resultado.Filas);
    }

    [Fact]
    public async Task Csv_sigue_funcionando_con_titulo_cargo_abono_y_concepto_de_dos_columnas()
    {
        var csv = System.Text.Encoding.UTF8.GetBytes("""
            Extracto de la cuenta;;;;
            Fecha;Concepto;Detalle;Cargo;Abono
            01/11/2026;COMPRA;LIDL;12,30;
            02/11/2026;BIZUM;;;20,00
            """);
        var mapeo = new ColumnMapping
        {
            FechaColumn = "Fecha", ConceptoColumn = "Concepto+Detalle", CargoColumn = "Cargo", AbonoColumn = "Abono",
            DecimalSeparator = "coma", CuentaNombre = "Banco"
        };

        var resultado = await new GenericBankCsvParser().ParseAsync(csv, mapeo);

        Assert.Empty(resultado.Errores);
        Assert.Equal(
        [
            new MovimientoImportDto(new DateTime(2026, 11, 1), "COMPRA · LIDL", 12.30m, TipoMovimiento.Gasto),
            new MovimientoImportDto(new DateTime(2026, 11, 2), "BIZUM", 20m, TipoMovimiento.Ingreso),
        ], resultado.Filas);
    }

    [Fact]
    public async Task Archivo_que_no_es_Excel_da_error_y_no_excepcion()
    {
        var resultado = await new GenericBankExcelParser().ParseAsync([0x50, 0x4B, 0x03, 0x04, 1, 2, 3], MapeoCualquiera);

        Assert.Empty(resultado.Filas);
        Assert.Single(resultado.Errores);
    }

    private static byte[] CrearExcel(Action<IXLWorksheet> rellenar)
    {
        using var libro = new XLWorkbook();
        rellenar(libro.AddWorksheet("Movimientos"));
        using var stream = new MemoryStream();
        libro.SaveAs(stream);
        return stream.ToArray();
    }

    private static void Fila(IXLWorksheet hoja, int fila, params object[] valores)
    {
        for (var i = 0; i < valores.Length; i++)
            hoja.Cell(fila, i + 1).Value = XLCellValue.FromObject(valores[i]);
    }
}
