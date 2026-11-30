using Kash.Application.Interfaces;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;

namespace Kash.Infrastructure.Services;

/// <summary>
/// Traduce un ISIN al ticker de Yahoo Finance con el que se valora la posición.
/// Busca la cotización en Xetra (.DE, en euros): es la más líquida y la más parecida al precio que muestra
/// Trade Republic. La búsqueda de Yahoo por ISIN casi nunca la devuelve (da Londres, Milán o un OTC de EE. UU.
/// sin volumen), así que, si no aparece, se busca otra vez por el nombre del producto y se acepta solo una
/// cotización de Xetra con exactamente el mismo nombre, para no confundir clases (Acc / Dist).
/// </summary>
public sealed class IsinResolverService : IIsinResolverService
{
    private const int MaxIntentos = 3;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<IsinResolverService> _logger;
    private static readonly ConcurrentDictionary<string, string> _cache = new();

    public IsinResolverService(IHttpClientFactory httpClientFactory, ILogger<IsinResolverService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<string> ResolveAsync(string isin, CancellationToken cancellationToken = default)
    {
        // Si ya lo buscamos antes, lo devolvemos inmediatamente sin llamar a la API
        if (_cache.TryGetValue(isin, out var cachedSymbol))
            return cachedSymbol;

        var porIsin = await BuscarAsync(isin, cancellationToken);
        if (porIsin is null)
        {
            // Sin respuesta tras los reintentos: no se cachea, para volver a intentarlo en la próxima importación.
            _logger.LogWarning("Se agotaron los reintentos para {Isin}. Se usará el ISIN como ticker.", isin);
            return isin;
        }

        if (porIsin.Count == 0)
        {
            _logger.LogWarning("Yahoo Finance no encontró el ISIN {Isin}", isin);
            _cache.TryAdd(isin, isin);
            return isin;
        }

        var ticker = SeleccionTicker.ElegirXetra(porIsin, nombre: null);

        if (ticker is null)
        {
            foreach (var nombre in SeleccionTicker.NombresABuscar(porIsin))
            {
                var porNombre = await BuscarAsync(nombre, cancellationToken);
                ticker = porNombre is null ? null : SeleccionTicker.ElegirXetra(porNombre, nombre);
                if (ticker is not null)
                {
                    _logger.LogInformation("ISIN {Isin}: se usa {Ticker} (Xetra) encontrado por el nombre \"{Nombre}\"", isin, ticker, nombre);
                    break;
                }
            }
        }

        ticker ??= SeleccionTicker.ElegirAlternativa(porIsin);
        _cache.TryAdd(isin, ticker);
        return ticker;
    }

    /// <summary>Resultados de la búsqueda de Yahoo, o null si no se pudo consultar tras los reintentos.</summary>
    private async Task<IReadOnlyList<CotizacionBusqueda>?> BuscarAsync(string consulta, CancellationToken cancellationToken)
    {
        for (int intento = 1; intento <= MaxIntentos; intento++)
        {
            try
            {
                var client = _httpClientFactory.CreateClient("YahooFinance");

                // Yahoo rechaza peticiones sin cabeceras de navegador.
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"/v1/finance/search?q={Uri.EscapeDataString(consulta)}&quotesCount=20&newsCount=0");
                request.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36");
                request.Headers.Add("Accept", "application/json");
                request.Headers.Add("Accept-Language", "en-US,en;q=0.9");

                var response = await client.SendAsync(request, cancellationToken);

                if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                {
                    _logger.LogWarning("Yahoo Finance devolvió 429 buscando \"{Consulta}\". Intento {Intento} de {Max}.", consulta, intento, MaxIntentos);
                    if (intento == MaxIntentos) break;
                    await Task.Delay(2000 * intento, cancellationToken);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
                return SeleccionTicker.LeerResultados(json);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error llamando a Yahoo Finance en el intento {Intento} buscando \"{Consulta}\"", intento, consulta);
                if (intento == MaxIntentos) break;
                await Task.Delay(2000 * intento, cancellationToken);
            }
        }

        return null;
    }
}

/// <summary>Un resultado de la búsqueda de Yahoo Finance.</summary>
internal sealed record CotizacionBusqueda(string Symbol, string? Exchange, string? LongName, string? Currency);

/// <summary>Reglas para elegir ticker entre los resultados de Yahoo (sin red, para poder probarlas).</summary>
internal static class SeleccionTicker
{
    /// <summary>Mercados OTC de EE. UU.: cotizan en USD, con poco volumen y precios de hace días.</summary>
    private static readonly HashSet<string> MercadosOtc = new(StringComparer.OrdinalIgnoreCase) { "PNK", "OQX", "OQB", "OEM", "OTC" };

    public static IReadOnlyList<CotizacionBusqueda> LeerResultados(JsonElement json)
    {
        if (!json.TryGetProperty("quotes", out var quotes) || quotes.ValueKind != JsonValueKind.Array)
            return [];

        static string? Texto(JsonElement q, string propiedad) =>
            q.TryGetProperty(propiedad, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        return quotes.EnumerateArray()
            .Select(q => (Symbol: Texto(q, "symbol"), q))
            .Where(x => !string.IsNullOrWhiteSpace(x.Symbol))
            .Select(x => new CotizacionBusqueda(x.Symbol!, Texto(x.q, "exchange"), Texto(x.q, "longname"), Texto(x.q, "currency")))
            .ToList();
    }

    /// <summary>
    /// Cotización en Xetra (.DE). Con <paramref name="nombre"/>, solo si su nombre largo es ese mismo
    /// (la búsqueda por nombre devuelve también productos parecidos que no son el que se busca).
    /// </summary>
    public static string? ElegirXetra(IEnumerable<CotizacionBusqueda> resultados, string? nombre) =>
        resultados.FirstOrDefault(q =>
            q.Symbol.EndsWith(".DE", StringComparison.OrdinalIgnoreCase) &&
            (nombre is null || MismoNombre(q.LongName, nombre)))?.Symbol;

    /// <summary>
    /// Nombres con los que buscar el producto en otras bolsas: el nombre largo de cada resultado y, si lleva
    /// delante el emisor ("iShares Physical Metals plc - iShares Physical Gold ETC"), también sin él.
    /// </summary>
    public static IReadOnlyList<string> NombresABuscar(IEnumerable<CotizacionBusqueda> resultados)
    {
        var nombres = new List<string>();
        foreach (var largo in resultados.Select(q => q.LongName).Where(n => !string.IsNullOrWhiteSpace(n)))
        {
            Añadir(largo!);
            var corte = largo!.IndexOf(" plc - ", StringComparison.OrdinalIgnoreCase);
            if (corte >= 0) Añadir(largo[(corte + " plc - ".Length)..]);
        }
        return nombres;

        void Añadir(string nombre)
        {
            nombre = Normalizar(nombre);
            if (nombre.Length > 0 && !nombres.Contains(nombre, StringComparer.OrdinalIgnoreCase)) nombres.Add(nombre);
        }
    }

    /// <summary>
    /// Sin Xetra: el criterio de siempre (Frankfurt, luego cualquiera en euros, luego el primero),
    /// pero dejando los mercados OTC para el final.
    /// </summary>
    public static string ElegirAlternativa(IReadOnlyList<CotizacionBusqueda> resultados)
    {
        var ordenados = resultados.OrderBy(q => EsOtc(q) ? 1 : 0).ToList(); // OrderBy es estable: respeta el orden de Yahoo
        return (ordenados.FirstOrDefault(q => q.Symbol.EndsWith(".F", StringComparison.OrdinalIgnoreCase))
                ?? ordenados.FirstOrDefault(q => string.Equals(q.Currency, "EUR", StringComparison.OrdinalIgnoreCase))
                ?? ordenados[0]).Symbol;
    }

    private static bool EsOtc(CotizacionBusqueda q) => q.Exchange is not null && MercadosOtc.Contains(q.Exchange);

    private static bool MismoNombre(string? a, string b) =>
        a is not null && string.Equals(Normalizar(a), Normalizar(b), StringComparison.OrdinalIgnoreCase);

    private static string Normalizar(string texto) =>
        string.Join(' ', texto.Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
