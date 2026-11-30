using System.Globalization;
using System.Text;
using Kash.Application.Features.Movimientos.Commands.Import.Models;

namespace Kash.Application.Features.Movimientos.Commands.Import.Parsers;

/// <summary>
/// Extracto de CaixaBank ("Exportar a Excel" en CaixaBankNow): unas filas de título y luego la cabecera
/// Fecha | Fecha valor | Movimiento | Más datos | Importe | Saldo, con el importe con signo (negativo = gasto).
/// "Movimiento" y "Más datos" se unen en la descripción para no perder el comercio esté en la que esté.
/// Formato tomado del importador abierto beancount-caixabank; sin un export real para contrastarlo.
/// </summary>
internal static class FormatoCaixaBank
{
    private static readonly string[] Cabecera = ["FECHA", "FECHA VALOR", "MOVIMIENTO", "MAS DATOS", "IMPORTE", "SALDO"];

    /// <summary>Si alguna de las primeras filas es la cabecera de CaixaBank, devuelve el mapeo de sus columnas.</summary>
    public static ColumnMapping AplicarSiCorresponde(List<string[]> filas, ColumnMapping map)
    {
        var esCaixaBank = filas.Take(25).Any(f =>
            f.Length >= Cabecera.Length && Cabecera.Select((c, i) => Normalizar(f[i]) == c).All(ok => ok));
        if (!esCaixaBank) return map;

        return map with
        {
            HasHeader = true,
            SkipRows = 0,
            FechaColumn = "Fecha",
            ConceptoColumn = "Movimiento+Más datos",
            ImporteColumn = "Importe",
            CargoColumn = null,
            AbonoColumn = null,
            DecimalSeparator = "auto"
        };
    }

    // "Más datos" / "MAS DATOS" / " más  datos ": mayúsculas, sin acentos ni espacios dobles.
    private static string Normalizar(string? texto)
    {
        var sinAcentos = new string((texto ?? "").Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        return string.Join(' ', sinAcentos.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
