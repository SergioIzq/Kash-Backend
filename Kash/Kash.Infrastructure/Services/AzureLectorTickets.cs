using System.Diagnostics;
using Azure;
using Azure.AI.DocumentIntelligence;
using Kash.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Kash.Infrastructure.Services;

/// <summary>
/// Lector de tickets con Azure AI Document Intelligence (modelo prebuilt-receipt, plan F0).
/// Endpoint y clave en Kash:Azure:DocumentIntelligence:Endpoint / :Key (user-secrets o variables de entorno).
/// Registrado por el escaneo de Kash.Infrastructure.Services (Scrutor).
/// Nunca registra el contenido del ticket: solo qué campos se encontraron, la duración y el código de error.
/// </summary>
public sealed class AzureLectorTickets : ILectorTickets
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly DocumentIntelligenceClient? _client;
    private readonly ILogger<AzureLectorTickets> _logger;

    public AzureLectorTickets(IConfiguration configuration, ILogger<AzureLectorTickets> logger)
        : this(CrearCliente(configuration), logger)
    {
    }

    internal AzureLectorTickets(DocumentIntelligenceClient? client, ILogger<AzureLectorTickets> logger)
    {
        _client = client;
        _logger = logger;
    }

    public async Task<ReciboLeido?> LeerAsync(Stream archivo, CancellationToken cancellationToken = default)
    {
        if (_client is null)
        {
            _logger.LogWarning("Lectura de ticket no disponible: falta Kash:Azure:DocumentIntelligence:Endpoint/Key");
            return null;
        }

        var cronometro = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        try
        {
            var opciones = new AnalyzeDocumentOptions("prebuilt-receipt", await BinaryData.FromStreamAsync(archivo, timeout.Token))
            {
                Locale = "es-ES"
            };
            var operacion = await _client.AnalyzeDocumentAsync(WaitUntil.Completed, opciones, timeout.Token);
            var recibo = Mapear(operacion.Value);

            _logger.LogInformation(
                "Ticket leído en {Ms} ms: total {Total}, fecha {Fecha}, comercio {Comercio}",
                cronometro.ElapsedMilliseconds, recibo.Total is not null, recibo.Fecha is not null, recibo.Comercio is not null);
            return recibo;
        }
        catch (RequestFailedException ex)
        {
            // 429/403 = cuota del plan F0 agotada o límite de peticiones por segundo.
            _logger.LogWarning("Azure no pudo leer el ticket en {Ms} ms: HTTP {Status}, código {Codigo}",
                cronometro.ElapsedMilliseconds, ex.Status, ex.ErrorCode);
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Azure no respondió al leer el ticket en {Segundos} s", Timeout.TotalSeconds);
            return null;
        }
    }

    internal static ReciboLeido Mapear(AnalyzeResult resultado)
    {
        var campos = resultado.Documents.FirstOrDefault()?.Fields;
        if (campos is null) return new ReciboLeido(null, null, null, null, resultado.Content);

        campos.TryGetValue("Total", out var total);
        campos.TryGetValue("TransactionDate", out var fecha);
        campos.TryGetValue("MerchantName", out var comercio);

        // Total es el importe final del recibo (no Subtotal ni lo entregado/cambio, que son otros campos).
        var importe = total?.ValueCurrency?.Amount ?? total?.ValueDouble;

        return new ReciboLeido(
            importe is null ? null : Math.Round((decimal)importe.Value, 2),
            importe is null ? null : total!.Confidence,
            fecha?.ValueDate is { } d ? DateOnly.FromDateTime(d.Date) : null,
            comercio?.ValueString ?? comercio?.Content,
            resultado.Content);
    }

    private static DocumentIntelligenceClient? CrearCliente(IConfiguration configuration)
    {
        var endpoint = configuration["Kash:Azure:DocumentIntelligence:Endpoint"];
        var key = configuration["Kash:Azure:DocumentIntelligence:Key"];
        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(key)
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
            return null;

        var opciones = new DocumentIntelligenceClientOptions();
        opciones.Retry.MaxRetries = 1; // F0: no gastar cuota reintentando; el usuario sigue a mano
        return new DocumentIntelligenceClient(uri, new AzureKeyCredential(key), opciones);
    }
}
