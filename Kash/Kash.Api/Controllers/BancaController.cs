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
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.VincularCuentaAsync(u, cuentaBancoId, request.CuentaKashId, request.ImportarDesde, ct));

    /// <summary>Pone el saldo de la cuenta de Kash vinculada igual al último saldo leído del banco.</summary>
    [HttpPost("cuentas/{cuentaBancoId:guid}/ajustar-saldo")]
    public async Task<IActionResult> AjustarSaldo(Guid cuentaBancoId, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.AjustarSaldoAsync(u, cuentaBancoId, ct));

    // ---------- Bandeja ----------

    [HttpGet("pendientes")]
    public async Task<IActionResult> GetPendientes(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.GetPendientesAsync(u, ct));

    /// <summary>Activa o desactiva la creación automática de los movimientos claros al sincronizar.</summary>
    [HttpPut("configuracion/auto-aceptar")]
    public async Task<IActionResult> SetAutoAceptar([FromBody] AutoAceptarRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.SetAutoAceptarAsync(u, request.Activo, ct));

    /// <summary>Lo creado automáticamente en los últimos 7 días.</summary>
    [HttpGet("pendientes/automaticos")]
    public async Task<IActionResult> GetAutomaticos(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.GetAutomaticosAsync(u, ct));

    /// <summary>Borra lo creado automáticamente y lo devuelve a la bandeja (ya no se aceptará solo).</summary>
    [HttpPost("pendientes/{id:guid}/deshacer-automatico")]
    public async Task<IActionResult> DeshacerAutomatico(Guid id, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.DeshacerAutomaticoAsync(u, id, ct));

    /// <summary>Ids de gastos, ingresos y traspasos de Kash que el banco ha confirmado.</summary>
    [HttpGet("confirmados")]
    public async Task<IActionResult> GetConfirmados(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.GetConfirmadosAsync(u, ct));

    /// <summary>Apuntados a mano en cuentas vinculadas que, pasados 5 días, no aparecen en el banco.</summary>
    [HttpGet("sin-confirmar")]
    public async Task<IActionResult> GetSinConfirmar(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.GetSinConfirmarAsync(u, ct));

    /// <summary>Movimientos ya leídos del banco parecidos a ese gasto o ingreso, también los aceptados y descartados.</summary>
    [HttpGet("sin-confirmar/{id:guid}/candidatos")]
    public async Task<IActionResult> GetCandidatos(Guid id, [FromQuery] string tipo, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.GetCandidatosAsync(u, tipo, id, ct));

    /// <summary>Lo enlaza con ese movimiento del banco. 409 si ya tiene otro en Kash y no se indica cuál conservar.</summary>
    [HttpPost("sin-confirmar/{id:guid}/enlazar")]
    public async Task<IActionResult> Enlazar(Guid id, [FromBody] EnlazarBancoRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.EnlazarAsync(u, request.Tipo, id, request.MovimientoBancoId, request.Conservar, ct));

    /// <summary>Lo da por bueno aunque el banco no lo confirme: deja de salir en el aviso.</summary>
    [HttpPost("sin-confirmar/{id:guid}/verificar")]
    public async Task<IActionResult> Verificar(Guid id, [FromBody] VerificarRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.VerificarAsync(u, request.Tipo, id, ct));

    [HttpDelete("sin-confirmar/{id:guid}/verificar")]
    public async Task<IActionResult> QuitarVerificacion(Guid id, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.QuitarVerificacionAsync(u, id, ct));

    /// <summary>
    /// Saca de la bandeja lo que ya estaba registrado en Kash (mismo importe y tipo en la cuenta vinculada, ±3 días)
    /// y devuelve lo emparejado para enseñárselo al usuario. Llamarlo antes de GET pendientes.
    /// </summary>
    [HttpPost("pendientes/emparejar")]
    public async Task<IActionResult> EmparejarPendientes(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.EmparejarPendientesAsync(u, ct));

    /// <summary>Confirma que el pendiente es la ocurrencia de un programado sugerida en la bandeja.</summary>
    [HttpPost("pendientes/{id:guid}/programado")]
    public async Task<IActionResult> ConfirmarProgramado(Guid id, [FromBody] ConfirmarProgramadoRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.ConfirmarProgramadoAsync(u, id, request.Tipo, request.ProgramadoId, request.FechaPrevista, ct));

    /// <summary>El pendiente no es ninguno de los programados sugeridos: sigue el flujo normal y no se vuelve a sugerir.</summary>
    [HttpPost("pendientes/{id:guid}/rechazar-programado")]
    public async Task<IActionResult> RechazarProgramado(Guid id, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.RechazarProgramadoAsync(u, id, ct));

    /// <summary>Acepta un pendiente suelto como traspaso con otra cuenta tuya (p. ej. una sin banco vinculado).</summary>
    [HttpPost("pendientes/{id:guid}/traspaso")]
    public async Task<IActionResult> ConfirmarTraspasoUnLado(Guid id, [FromBody] TraspasoUnLadoRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.ConfirmarTraspasoUnLadoAsync(u, id, request.CuentaKashId, request.OtroLadoIncluido, ct));

    /// <summary>Convierte en traspaso un gasto o ingreso ya creado (p. ej. la nómina que pasas a otra cuenta).</summary>
    [HttpPost("convertir-en-traspaso")]
    public async Task<IActionResult> ConvertirEnTraspaso([FromBody] ConvertirEnTraspasoRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.ConvertirEnTraspasoAsync(u, request.Tipo, request.MovimientoId, request.CuentaKashId, request.OtroLadoIncluido, ct));

    /// <summary>Acepta una pareja de pendientes (salida de una cuenta, entrada en otra) como un único traspaso.</summary>
    [HttpPost("pendientes/traspaso")]
    public async Task<IActionResult> ConfirmarTraspaso([FromBody] ConfirmarTraspasoRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.ConfirmarTraspasoAsync(u, request.GastoId, request.IngresoId, ct));

    [HttpPost("pendientes/confirmar")]
    public async Task<IActionResult> Confirmar([FromBody] ConfirmarPendientesRequest request, CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.ConfirmarPendientesAsync(u, request.Items ?? [], ct, aprender: true));

    /// <summary>Reglas que Kash propone: comercios que has clasificado siempre igual y aún no tienen regla.</summary>
    [HttpGet("sugerencias-reglas")]
    public async Task<IActionResult> GetSugerenciasReglas(CancellationToken ct)
        => RequireCurrentUserId(out var u) ?? Responder(await _banca.GetSugerenciasReglasAsync(u, ct));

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
public sealed record VincularCuentaRequest(Guid? CuentaKashId, DateTime? ImportarDesde = null);
public sealed record ConfirmarPendientesRequest(List<MovimientoBancoConfirmar>? Items);
public sealed record DescartarPendientesRequest(List<Guid>? Ids);
public sealed record ConfirmarTraspasoRequest(Guid GastoId, Guid IngresoId);
public sealed record AutoAceptarRequest(bool Activo);
/// <param name="Conservar">"apuntado" o "existente"; solo si el movimiento del banco ya tiene otro en Kash.</param>
public sealed record EnlazarBancoRequest(string Tipo, Guid MovimientoBancoId, string? Conservar = null);
public sealed record VerificarRequest(string Tipo);
public sealed record ConfirmarProgramadoRequest(string Tipo, Guid ProgramadoId, DateTime FechaPrevista);
/// <param name="OtroLadoIncluido">El saldo de la otra cuenta ya refleja este dinero: no se le suma ni resta.</param>
public sealed record TraspasoUnLadoRequest(Guid CuentaKashId, bool OtroLadoIncluido = false);
public sealed record ConvertirEnTraspasoRequest(string Tipo, Guid MovimientoId, Guid CuentaKashId, bool OtroLadoIncluido = false);
