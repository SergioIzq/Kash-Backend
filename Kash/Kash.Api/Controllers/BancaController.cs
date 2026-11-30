using Kash.Application.Features.Banca;
using Kash.Application.Interfaces;
using Kash.Domain.Errors;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SergioIzq.AspNetCore.Kernel.Controllers;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Api.Controllers;

/// <summary>
/// Conexión bancaria con Enable Banking (solo lectura), con la aplicación de cada usuario.
/// Llama directamente a <see cref="IBancaService"/>: un servicio por caso de uso no aportaría nada sobre MediatR aquí.
/// </summary>
[Authorize]
[ApiController]
[Route("api/banca")]
public class BancaController : AbsController
{
    private const long TamanoMaximoClave = 32 * 1024;
    private readonly IBancaService _banca;

    public BancaController(ISender sender, IBancaService banca) : base(sender) => _banca = banca;

    // ---------- Credenciales ----------

    [HttpGet("configuracion")]
    public async Task<IActionResult> GetConfiguracion(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.GetConfiguracionAsync(u, ct));

    /// <summary>multipart: applicationId + privateKey (archivo .pem). La clave se guarda cifrada y nunca se devuelve.</summary>
    [HttpPut("configuracion")]
    public async Task<IActionResult> GuardarConfiguracion([FromForm] GuardarConfiguracionBancaRequest request, CancellationToken ct)
    {
        if (RequireCurrentUserId(out var u) is { } unauthorized) return unauthorized;
        if (request.PrivateKey is null || request.PrivateKey.Length is 0 or > TamanoMaximoClave)
            return BadRequest(Result.Failure(BancaErrors.CredencialesNoValidas("Falta el archivo .pem de la clave privada.")));

        using var lector = new StreamReader(request.PrivateKey.OpenReadStream());
        var pem = await lector.ReadToEndAsync(ct);
        return Responder(await _banca.GuardarConfiguracionAsync(u, request.ApplicationId ?? "", pem, ct));
    }

    [HttpDelete("configuracion")]
    public async Task<IActionResult> BorrarConfiguracion(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.BorrarConfiguracionAsync(u, ct));

    // ---------- Bancos y conexiones ----------

    [HttpGet("bancos")]
    public async Task<IActionResult> GetBancos([FromQuery] string pais = "ES", CancellationToken ct = default)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.GetBancosAsync(u, pais, ct));

    [HttpPost("conexiones")]
    public async Task<IActionResult> Conectar([FromBody] ConectarBancoRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.IniciarConexionAsync(u, request.Banco, request.Pais, ct));

    [HttpPost("conexiones/completar")]
    public async Task<IActionResult> Completar([FromBody] CompletarConexionRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.CompletarConexionAsync(u, request.Code, request.State, ct));

    [HttpGet("conexiones")]
    public async Task<IActionResult> GetConexiones(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.GetConexionesAsync(u, ct));

    /// <summary>Encola la sincronización; el resultado se consulta en GET conexiones/{id}/sincronizacion.</summary>
    [HttpPost("conexiones/{id:guid}/sincronizar")]
    public async Task<IActionResult> Sincronizar(Guid id, CancellationToken ct)
    {
        if (RequireCurrentUserId(out var usuarioId) is { } unauthorized) return unauthorized;

        var resultado = await _banca.SincronizarAsync(usuarioId, id, ct);
        if (resultado.IsFailure) return Responder(resultado);

        return AcceptedAtAction(nameof(GetSincronizacion), new { id }, resultado.Value);
    }

    [HttpGet("conexiones/{id:guid}/sincronizacion")]
    public async Task<IActionResult> GetSincronizacion(Guid id, CancellationToken ct)
        => RequireCurrentUserId(out var usuarioId) ?? Responder(await _banca.GetSincronizacionAsync(usuarioId, id, ct));

    [HttpDelete("conexiones/{id:guid}")]
    public async Task<IActionResult> Desconectar(Guid id, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.BorrarConexionAsync(u, id, ct));

    [HttpPut("cuentas/{cuentaBancoId:guid}")]
    public async Task<IActionResult> VincularCuenta(Guid cuentaBancoId, [FromBody] VincularCuentaRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.VincularCuentaAsync(u, cuentaBancoId, request.CuentaKashId, ct));

    // ---------- Bandeja ----------

    [HttpGet("pendientes")]
    public async Task<IActionResult> GetPendientes(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.GetPendientesAsync(u, ct));

    [HttpPost("pendientes/confirmar")]
    public async Task<IActionResult> Confirmar([FromBody] ConfirmarPendientesRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.ConfirmarPendientesAsync(u, request.Items ?? [], ct));

    [HttpPost("pendientes/descartar")]
    public async Task<IActionResult> Descartar([FromBody] DescartarPendientesRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.DescartarPendientesAsync(u, request.Ids ?? [], ct));

    // El kernel no tiene códigos para 429, 502 ni 503.
    private IActionResult Responder<T>(Result<T> result)
        => result.IsFailure && CodigoEspecial(result.Error) is { } status ? StatusCode(status, Result.Failure(result.Error)) : HandleResult(result);

    private IActionResult Responder(Result result)
        => result.IsFailure && CodigoEspecial(result.Error) is { } status ? StatusCode(status, result) : HandleResult(result);

    private static int? CodigoEspecial(Error error) => error.Code switch
    {
        "Banca.SincronizacionReciente" or "Banca.LimiteBancoAlcanzado" => StatusCodes.Status429TooManyRequests,
        "Banca.SincronizacionNoDisponible" => StatusCodes.Status503ServiceUnavailable,
        "Banca.ErrorBanco" => StatusCodes.Status502BadGateway,
        _ => null
    };
}

public sealed class GuardarConfiguracionBancaRequest
{
    public string? ApplicationId { get; set; }
    public IFormFile? PrivateKey { get; set; }
}

public sealed record ConectarBancoRequest(string Banco, string Pais = "ES");
public sealed record CompletarConexionRequest(string Code, string State);
public sealed record VincularCuentaRequest(Guid? CuentaKashId);
public sealed record ConfirmarPendientesRequest(List<MovimientoBancoConfirmar>? Items);
public sealed record DescartarPendientesRequest(List<Guid>? Ids);
