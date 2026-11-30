using System.Globalization;
using System.Text;
using ExcelDataReader;
using Kash.Application.Features.Movimientos.Commands.Import.Models;

namespace Kash.Application.Features.Movimientos.Commands.Import.Parsers;

/// <summary>
/// Extractos en Excel (.xls y .xlsx): lee la primera hoja como texto y la interpreta con el mismo mapeo que
/// un CSV (cabecera por nombre, filas de título que se saltan, formato de CaixaBank detectado solo).
/// </summary>
public sealed class GenericBankExcelParser
{
    static GenericBankExcelParser()
    {
        // Los .xls antiguos guardan el texto con páginas de código de Windows (p. ej. 1252).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public Task<MovimientoParseResult> ParseAsync(byte[] content, ColumnMapping map, CancellationToken ct = default)
    {
        var filas = new List<string[]>();
        try
        {
            using var stream = new MemoryStream(content);
            using var reader = ExcelReaderFactory.CreateReader(stream);
            while (reader.Read())
            {
                var celdas = new string[reader.FieldCount];
                for (var i = 0; i < celdas.Length; i++)
                    celdas[i] = Texto(reader.GetValue(i), map.DecimalSeparator);
                filas.Add(celdas);
            }
        }
        catch (Exception ex) when (ex is ExcelDataReader.Exceptions.ExcelReaderException or InvalidDataException or NotSupportedException)
        {
            return Task.FromResult(new MovimientoParseResult([],
                [new MovimientoImportError(0, "", $"No se pudo leer el Excel: {ex.Message}")]));
        }

        return Task.FromResult(GenericBankCsvParser.ParseFilas(filas, map, " | "));
    }

    /// <summary>
    /// Celda → texto que entiende el parser: fechas como dd/MM/yyyy, números sin separador de miles y con el
    /// separador decimal que espere el mapeo.
    /// </summary>
    internal static string Texto(object? valor, string separadorDecimal) => valor switch
    {
        null => "",
        DateTime fecha => fecha.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
        double or decimal or float or int or long => Numero(Convert.ToDecimal(valor, CultureInfo.InvariantCulture), separadorDecimal),
        _ => Convert.ToString(valor, CultureInfo.InvariantCulture) ?? ""
    };

    private static string Numero(decimal valor, string separadorDecimal)
    {
        var texto = valor.ToString("0.############", CultureInfo.InvariantCulture);
        return separadorDecimal == "coma" ? texto.Replace('.', ',') : texto;
    }
}
