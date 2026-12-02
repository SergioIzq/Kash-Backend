using Kash.Application.Interfaces;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Api.Controllers;

/// <summary>
/// Alta y baja de los dispositivos que reciben notificaciones push (Web Push).
/// Llama directamente a <see cref="IPushService"/>, como <see cref="BancaController"/>.
/// </summary>
[Authorize]
[ApiController]
[Route("api/notificaciones-push")]
public class NotificacionesPushController : AbsController
{
    private readonly IPushService _push;

    public NotificacionesPushController(ISender sender, IPushService push) : base(sender) => _push = push;

    /// <summary>Clave pública VAPID para <c>pushManager.subscribe</c>. 503 si el servidor no tiene push configurado.</summary>
    [HttpGet("clave")]
    public IActionResult GetClave()
    {
        if (RequireCurrentUserId(out _) is { } unauthorized) return unauthorized;
        return _push.ClavePublica is { } clave
            ? Ok(new ClavePushResponse(clave))
            : StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    [HttpPost("suscripciones")]
    public async Task<IActionResult> Suscribir([FromBody] SuscripcionPushRequest request, CancellationToken ct)
    {
        if (RequireCurrentUserId(out var u) is { } unauthorized) return unauthorized;
        var datos = new PushSuscripcionDatos(request.Endpoint ?? "", request.Keys?.P256dh ?? "", request.Keys?.Auth ?? "");
        return Responder(await _push.SuscribirAsync(u, datos, Request.Headers.UserAgent.ToString(), ct));
    }

    /// <summary>POST en lugar de DELETE con cuerpo: algunos proxies descartan el cuerpo de un DELETE.</summary>
    [HttpPost("suscripciones/baja")]
    public async Task<IActionResult> Desuscribir([FromBody] BajaPushRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _push.DesuscribirAsync(u, request.Endpoint ?? "", ct));

    /// <summary>Qué tipos de aviso recibe el usuario (en todos sus dispositivos). Sin guardar, todos activos.</summary>
    [HttpGet("preferencias")]
    public async Task<IActionResult> GetPreferencias(CancellationToken ct)
    {
        if (RequireCurrentUserId(out var u) is { } unauthorized) return unauthorized;
        return Ok(await _push.GetPreferenciasAsync(u, ct));
    }

    [HttpPut("preferencias")]
    public async Task<IActionResult> GuardarPreferencias([FromBody] PreferenciasPush request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _push.GuardarPreferenciasAsync(u, request, ct));

    [HttpPost("prueba")]
    public async Task<IActionResult> Prueba(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _push.EnviarPruebaAsync(u, ct));

    private IActionResult Responder(Result result)
        => result.IsFailure && result.Error.Code == "Push.NoConfigurado"
            ? StatusCode(StatusCodes.Status503ServiceUnavailable, result)
            : HandleResult(result);
}

public record ClavePushResponse(string ClavePublica);

/// <summary>Mismo formato que <c>PushSubscription.toJSON()</c> del navegador.</summary>
public record SuscripcionPushRequest(string? Endpoint, SuscripcionPushKeys? Keys);

public record SuscripcionPushKeys(string? P256dh, string? Auth);

public record BajaPushRequest(string? Endpoint);
