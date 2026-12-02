using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kash.Application.Interfaces;
using Kash.Domain.Errors;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using WebPush;

namespace Kash.Infrastructure.Services;

/// <summary>
/// Notificaciones Web Push con VAPID. Claves en Kash:WebPush:PublicKey / :PrivateKey / :Subject
/// (user-secrets o variables de entorno Kash__WebPush__*). Sin ellas el servicio queda desactivado sin errores.
/// El payload sigue el formato del service worker de Angular (<c>{ notification: { … } }</c>), que muestra la
/// notificación y, al pulsarla, abre o enfoca la app en <c>data.onActionClick.default.url</c>.
/// </summary>
public sealed class PushService : IPushService
{
    private const int MaxSuscripcionesPorUsuario = 10;
    private const int SegundosVida = 24 * 60 * 60;
    private const string Icono = "/icons/icon-192x192.png";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly KashDbContext _db;
    private readonly ILogger<PushService> _logger;
    private readonly HttpClient _http;
    private readonly VapidDetails? _vapid;

    public PushService(KashDbContext db, IConfiguration configuration, IHttpClientFactory httpFactory, ILogger<PushService> logger)
    {
        _db = db;
        _logger = logger;
        _http = httpFactory.CreateClient(nameof(PushService));

        var seccion = configuration.GetSection("Kash:WebPush");
        var publica = seccion["PublicKey"];
        var privada = seccion["PrivateKey"];
        if (!string.IsNullOrWhiteSpace(publica) && !string.IsNullOrWhiteSpace(privada))
        {
            var subject = seccion["Subject"];
            _vapid = new VapidDetails(string.IsNullOrWhiteSpace(subject) ? "https://kash.sergioizq.com" : subject, publica, privada);
        }
    }

    public string? ClavePublica => _vapid?.PublicKey;

    public async Task<Result> SuscribirAsync(Guid usuarioId, PushSuscripcionDatos datos, string? userAgent, CancellationToken ct = default)
    {
        if (_vapid is null) return Result.Failure(PushErrors.NoConfigurado);
        if (!EsValida(datos)) return Result.Failure(PushErrors.SuscripcionNoValida);

        var hash = Hash(datos.Endpoint);
        var agente = userAgent is { Length: > 300 } ? userAgent[..300] : userAgent;

        // El mismo dispositivo puede volver a suscribirse (claves nuevas) o pasar a otra cuenta al cambiar de usuario.
        var actualizadas = await _db.PushSuscripciones
            .Where(s => s.EndpointHash == hash)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.UsuarioId, usuarioId)
                .SetProperty(s => s.P256dh, datos.P256dh)
                .SetProperty(s => s.Auth, datos.Auth)
                .SetProperty(s => s.UserAgent, agente), ct);

        if (actualizadas == 0)
        {
            _db.PushSuscripciones.Add(new PushSuscripcionRecord
            {
                Id = Guid.NewGuid(),
                UsuarioId = usuarioId,
                Endpoint = datos.Endpoint,
                EndpointHash = hash,
                P256dh = datos.P256dh,
                Auth = datos.Auth,
                UserAgent = agente,
                FechaCreacion = DateTime.UtcNow
            });
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Dos altas simultáneas del mismo dispositivo: la otra ya la guardó.
                _db.ChangeTracker.Clear();
            }

            await PodarAsync(usuarioId, ct);
        }

        return Result.Success();
    }

    public async Task<Result> DesuscribirAsync(Guid usuarioId, string endpoint, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return Result.Success();
        var hash = Hash(endpoint);
        await _db.PushSuscripciones.Where(s => s.EndpointHash == hash && s.UsuarioId == usuarioId).ExecuteDeleteAsync(ct);
        return Result.Success();
    }

    public async Task<int> EnviarAsync(Guid usuarioId, NotificacionPush notificacion, CancellationToken ct = default)
    {
        if (_vapid is null) return 0;
        if (!await QuiereAsync(usuarioId, notificacion.Tipo, ct)) return 0;
        return await EnviarSinComprobarAsync(usuarioId, notificacion, ct);
    }

    public async Task<int> EnviarUnaVezAsync(Guid usuarioId, string clave, NotificacionPush notificacion, CancellationToken ct = default)
    {
        if (_vapid is null) return 0;
        if (!await QuiereAsync(usuarioId, notificacion.Tipo, ct)) return 0;
        if (!await _db.PushSuscripciones.AnyAsync(s => s.UsuarioId == usuarioId, ct)) return 0;

        // Reservar la clave antes de enviar: el índice único impide que dos ejecuciones manden el mismo aviso.
        _db.PushAvisosEnviados.Add(new PushAvisoEnviadoRecord { Id = Guid.NewGuid(), UsuarioId = usuarioId, Clave = clave, Fecha = DateTime.UtcNow });
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();
            return 0; // ya enviado
        }

        return await EnviarSinComprobarAsync(usuarioId, notificacion, ct);
    }

    public async Task<PreferenciasPush> GetPreferenciasAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var p = await _db.PushPreferencias.AsNoTracking().FirstOrDefaultAsync(x => x.UsuarioId == usuarioId, ct);
        return p is null ? new PreferenciasPush(true, true, true, true) : new PreferenciasPush(p.Banco, p.Presupuesto, p.Programados, p.Resumen);
    }

    public async Task<Result> GuardarPreferenciasAsync(Guid usuarioId, PreferenciasPush preferencias, CancellationToken ct = default)
    {
        var ahora = DateTime.UtcNow;
        var actualizadas = await _db.PushPreferencias.Where(x => x.UsuarioId == usuarioId).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.Banco, preferencias.Banco)
            .SetProperty(x => x.Presupuesto, preferencias.Presupuesto)
            .SetProperty(x => x.Programados, preferencias.Programados)
            .SetProperty(x => x.Resumen, preferencias.Resumen)
            .SetProperty(x => x.FechaActualizacion, ahora), ct);
        if (actualizadas == 0)
        {
            _db.PushPreferencias.Add(new PushPreferenciaRecord
            {
                UsuarioId = usuarioId,
                Banco = preferencias.Banco,
                Presupuesto = preferencias.Presupuesto,
                Programados = preferencias.Programados,
                Resumen = preferencias.Resumen,
                FechaActualizacion = ahora
            });
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                _db.ChangeTracker.Clear(); // guardado a la vez desde otro dispositivo: vale el otro
            }
        }
        return Result.Success();
    }

    private async Task<bool> QuiereAsync(Guid usuarioId, TipoAvisoPush tipo, CancellationToken ct)
    {
        if (tipo == TipoAvisoPush.General) return true;
        var p = await GetPreferenciasAsync(usuarioId, ct);
        return tipo switch
        {
            TipoAvisoPush.Banco => p.Banco,
            TipoAvisoPush.Presupuesto => p.Presupuesto,
            TipoAvisoPush.Programados => p.Programados,
            TipoAvisoPush.Resumen => p.Resumen,
            _ => true
        };
    }

    private async Task<int> EnviarSinComprobarAsync(Guid usuarioId, NotificacionPush notificacion, CancellationToken ct)
    {
        var suscripciones = await _db.PushSuscripciones.AsNoTracking()
            .Where(s => s.UsuarioId == usuarioId)
            .Select(s => new { s.Id, s.Endpoint, s.P256dh, s.Auth })
            .ToListAsync(ct);
        if (suscripciones.Count == 0) return 0;

        var payload = Payload(notificacion);
        var cliente = new WebPushClient(_http);
        var enviadas = new List<Guid>();
        var caducadas = new List<Guid>();

        foreach (var s in suscripciones)
        {
            try
            {
                await cliente.SendNotificationAsync(
                    new PushSubscription(s.Endpoint, s.P256dh, s.Auth),
                    payload,
                    new Dictionary<string, object> { ["vapidDetails"] = _vapid, ["TTL"] = SegundosVida },
                    ct);
                enviadas.Add(s.Id);
            }
            catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
            {
                // El usuario quitó el permiso o desinstaló la app: la suscripción ya no sirve.
                caducadas.Add(s.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "No se pudo enviar la notificación push {Tag} a la suscripción {SuscripcionId}", notificacion.Tag, s.Id);
            }
        }

        if (caducadas.Count > 0)
            await _db.PushSuscripciones.Where(s => caducadas.Contains(s.Id)).ExecuteDeleteAsync(CancellationToken.None);
        if (enviadas.Count > 0)
        {
            var ahora = DateTime.UtcNow;
            await _db.PushSuscripciones.Where(s => enviadas.Contains(s.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.UltimoEnvio, ahora), CancellationToken.None);
        }

        _logger.LogInformation("Push {Tag} para {UsuarioId}: {Enviadas} enviadas, {Caducadas} caducadas de {Total}",
            notificacion.Tag, usuarioId, enviadas.Count, caducadas.Count, suscripciones.Count);
        return enviadas.Count;
    }

    public async Task<Result> EnviarPruebaAsync(Guid usuarioId, CancellationToken ct = default)
    {
        if (_vapid is null) return Result.Failure(PushErrors.NoConfigurado);
        var enviadas = await EnviarSinComprobarAsync(usuarioId,
            new NotificacionPush("Notificaciones activadas", "Así te avisará Kash de lo importante.", "/", "prueba"), ct);
        return enviadas > 0 ? Result.Success() : Result.Failure(PushErrors.SinDispositivos);
    }

    /// <summary>Formato del service worker de Angular (SwPush): muestra la notificación y abre la URL al pulsarla.</summary>
    private static string Payload(NotificacionPush n) => JsonSerializer.Serialize(new
    {
        notification = new
        {
            title = n.Titulo,
            body = n.Cuerpo,
            icon = Icono,
            badge = Icono,
            tag = n.Tag,
            renotify = n.Tag is not null,
            lang = "es",
            data = new
            {
                url = n.Url,
                onActionClick = new
                {
                    @default = new { operation = "navigateLastFocusedOrOpen", url = n.Url }
                }
            }
        }
    }, Json);

    /// <summary>Como mucho 10 dispositivos por usuario: se borran los que llevan más tiempo sin recibir nada.</summary>
    private async Task PodarAsync(Guid usuarioId, CancellationToken ct)
    {
        var sobrantes = await _db.PushSuscripciones.AsNoTracking()
            .Where(s => s.UsuarioId == usuarioId)
            .OrderByDescending(s => s.UltimoEnvio ?? s.FechaCreacion)
            .Skip(MaxSuscripcionesPorUsuario)
            .Select(s => s.Id)
            .ToListAsync(ct);
        if (sobrantes.Count > 0)
            await _db.PushSuscripciones.Where(s => sobrantes.Contains(s.Id)).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Servicios push de los navegadores. El servidor hace POST al endpoint que manda el cliente: limitarlo a estos
    /// dominios evita que una suscripción falsa lo use para llamar a direcciones arbitrarias (SSRF).
    /// </summary>
    private static readonly string[] ServiciosPush =
    [
        "fcm.googleapis.com",           // Chrome, Edge (Android y escritorio), Samsung Internet…
        "push.apple.com",               // Safari / app instalada en iPhone (web.push.apple.com)
        "push.services.mozilla.com",    // Firefox
        "notify.windows.com"            // Edge antiguo en Windows (wns2-*.notify.windows.com)
    ];

    private static bool EsServicioPush(string host) =>
        ServiciosPush.Any(d => host.Equals(d, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));

    private static bool EsValida(PushSuscripcionDatos d) =>
        Uri.TryCreate(d.Endpoint, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && EsServicioPush(uri.Host)
        && d.Endpoint.Length <= 2000
        && d.P256dh is { Length: > 0 and <= 200 }
        && d.Auth is { Length: > 0 and <= 100 };

    private static string Hash(string endpoint) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint))).ToLowerInvariant();
}
