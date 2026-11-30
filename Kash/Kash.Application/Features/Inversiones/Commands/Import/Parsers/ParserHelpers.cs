using System.Globalization;

namespace Kash.Application.Features.Inversiones.Commands.Import.Parsers;

internal static class ParserHelpers
{
    internal static string InferirTipo(string isin, string nombre)
    {
        var n = nombre.ToUpperInvariant();
        var i = isin.ToUpperInvariant();

        // Hemos añadido S&P, NASDAQ, STOXX y AMUNDI/ISHARES/VANGUARD como gestoras típicas
        if (n.Contains("ETF") || n.Contains("UCITS") || n.Contains("INDEX") ||
            n.Contains("MSCI") || n.Contains("FTSE") || n.Contains("S&P") ||
            n.Contains("NASDAQ") || n.Contains("STOXX") || n.Contains("ISHARES") ||
            n.Contains("VANGUARD") || n.Contains("AMUNDI"))
            return "etf";

        if (n.Contains("FUND") || n.Contains("SICAV") || n.Contains("FCP") ||
            n.Contains("FONDS"))
            return "fondo";

        if (n.Contains("BOND") || n.Contains("BONO") || n.Contains("OBLIG") ||
            n.Contains("TREASURY"))
            return "bono";

        if (i.Contains("BTC") || i.Contains("ETH") || i.Contains("USDT") ||
            n.Contains("CRYPTO"))
            return "cripto";

        return "accion";
    }

    /// <summary>
    /// Número en formato europeo ("1.690,00", "5,32") o con punto decimal ("1.5855590000", "618.34").
    /// Con ambos separadores, el último es el decimal. Con solo puntos, se tratan como miles únicamente si el
    /// fichero va con ';' (CSV europeo) y el valor tiene forma de miles ("1.690", "12.345.678").
    /// </summary>
    internal static bool TryParseDecimal(string? valor, string delimitador, out decimal resultado)
    {
        resultado = 0;
        if (string.IsNullOrWhiteSpace(valor)) return false;

        var v = valor.Trim().Replace(" ", "").Replace(" ", "");
        var ultimoPunto = v.LastIndexOf('.');
        var ultimaComa = v.LastIndexOf(',');

        if (ultimoPunto >= 0 && ultimaComa >= 0)
            v = ultimaComa > ultimoPunto
                ? v.Replace(".", "").Replace(",", ".")   // 1.690,00
                : v.Replace(",", "");                   // 1,690.00
        else if (ultimaComa >= 0)
            v = v.Replace(",", ".");                    // 5,32
        else if (ultimoPunto >= 0 && delimitador == ";"
                 && System.Text.RegularExpressions.Regex.IsMatch(v, @"^-?\d{1,3}(\.\d{3})+$"))
            v = v.Replace(".", "");                     // 1.690 en un CSV europeo

        return decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out resultado);
    }

    internal static string DetectDelimiter(string text)
    {
        var firstLine = text.Split('\n', 2)[0];
        return firstLine.Contains(';') ? ";" : ",";
    }
}
