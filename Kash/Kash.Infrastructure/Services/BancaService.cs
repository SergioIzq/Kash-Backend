using System.Security.Cryptography;
using Hangfire;
using Kash.Application.Features.Banca;
using Kash.Application.Features.Movimientos.Commands.Confirm;
using Kash.Application.Features.Movimientos.Commands.Import.Models;
using Kash.Application.Features.Movimientos.Commands.Preview;
using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Domain.Errors;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Infrastructure.Services;

/// <summary>
/// Conexión bancaria con Enable Banking usando la aplicación de cada usuario (modo restringido, uso personal).
/// Registrado por el escaneo de Kash.Infrastructure.Services (Scrutor).
/// Nunca registra en logs claves, tokens, IBAN ni descripciones: solo ids, recuentos y códigos de error.
/// </summary>
public sealed class BancaService : IBancaService
{
    private static readonly TimeSpan VidaState = TimeSpan.FromMinutes(15);
    // Los bancos permiten unas 4 lecturas al día por consentimiento sin el usuario presente (PSD2).
    private static readonly TimeSpan EntreSincronizacionesManuales = TimeSpan.FromHours(6);
    private static readonly TimeSpan MaxDuracionSincronizacion = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan MaxAntiguedadEstadoEnCurso = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AvisoCaducidad = TimeSpan.FromDays(7);
    private const int DiasPrimeraLectura = 90;
    private const int DiasMargen = 3;

    private readonly KashDbContext _db;
    private readonly IEnableBankingClient _client;
    private readonly IDataProtector _protector;
    private readonly IConfiguration _configuration;
    private readonly ISender _sender;
    private readonly PropuestaMovimientos _propuesta;
    private readonly IBackgroundJobClient _backgroundJobs;
    private readonly ILogger<BancaService> _logger;

    public BancaService(
        KashDbContext db,
        IEnableBankingClient client,
        IDataProtectionProvider dataProtection,
        IConfiguration configuration,
        ISender sender,
        PropuestaMovimientos propuesta,
        IBackgroundJobClient backgroundJobs,
        ILogger<BancaService> logger)
    {
        _db = db;
        _client = client;
        _protector = dataProtection.CreateProtector("Kash.Banca.ClavePrivada.v1");
        _configuration = configuration;
        _sender = sender;
        _propuesta = propuesta;
        _backgroundJobs = backgroundJobs;
        _logger = logger;
    }

    // ---------------------------------------------------------------- Configuración

    public async Task<Result<ConfiguracionBanca>> GetConfiguracionAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var config = await _db.BancaConfiguraciones.AsNoTracking().FirstOrDefaultAsync(c => c.UsuarioId == usuarioId, ct);
        return Result.Success(new ConfiguracionBanca(config is not null, config?.ApplicationId, config?.NombreAplicacion, UrlRetorno()));
    }

    public async Task<Result<ConfiguracionBanca>> GuardarConfiguracionAsync(Guid usuarioId, string applicationId, string clavePrivadaPem, CancellationToken ct = default)
    {
        applicationId = applicationId.Trim();
        if (applicationId.Length is 0 or > 100)
            return Result.Failure<ConfiguracionBanca>(BancaErrors.CredencialesNoValidas("Falta el Application ID."));

        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(clavePrivadaPem);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return Result.Failure<ConfiguracionBanca>(BancaErrors.CredencialesNoValidas("La clave privada no es una clave RSA en formato PEM."));
        }

        string nombre;
        try
        {
            nombre = await _client.GetNombreAplicacionAsync(new EnableBankingCredenciales(applicationId, clavePrivadaPem), ct);
        }
        catch (EnableBankingException ex)
        {
            _logger.LogWarning("Credenciales de Enable Banking rechazadas para {UsuarioId}: HTTP {Status} {Codigo}", usuarioId, ex.Status, ex.Codigo);
            return Result.Failure<ConfiguracionBanca>(BancaErrors.CredencialesNoValidas($"Enable Banking las ha rechazado: {ex.Message}"));
        }
        catch (HttpRequestException)
        {
            return Result.Failure<ConfiguracionBanca>(BancaErrors.ErrorBanco("No se pudo contactar con Enable Banking."));
        }

        var config = await _db.BancaConfiguraciones.AsTracking().FirstOrDefaultAsync(c => c.UsuarioId == usuarioId, ct);
        if (config is null)
        {
            config = new BancaConfiguracionRecord { UsuarioId = usuarioId };
            _db.BancaConfiguraciones.Add(config);
        }
        config.ApplicationId = applicationId;
        config.NombreAplicacion = nombre;
        config.ClavePrivadaCifrada = _protector.Protect(clavePrivadaPem);
        config.FechaActualizacion = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        _logger.LogInformation("Configuración de Enable Banking guardada para {UsuarioId}", usuarioId);
        return Result.Success(new ConfiguracionBanca(true, applicationId, nombre, UrlRetorno()));
    }

    public async Task<Result> BorrarConfiguracionAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var credenciales = await CredencialesAsync(usuarioId, ct);
        if (credenciales is not null)
        {
            var sesiones = await _db.BancaConexiones.AsNoTracking().Where(c => c.UsuarioId == usuarioId).Select(c => c.SessionId).ToListAsync(ct);
            foreach (var sesion in sesiones)
                await RevocarAsync(credenciales, sesion, ct);
        }

        await _db.BancaMovimientos.Where(m => m.UsuarioId == usuarioId).ExecuteDeleteAsync(ct);
        await _db.BancaCuentas.Where(c => c.UsuarioId == usuarioId).ExecuteDeleteAsync(ct);
        await _db.BancaConexiones.Where(c => c.UsuarioId == usuarioId).ExecuteDeleteAsync(ct);
        await _db.BancaAutorizaciones.Where(a => a.UsuarioId == usuarioId).ExecuteDeleteAsync(ct);
        await _db.BancaConfiguraciones.Where(c => c.UsuarioId == usuarioId).ExecuteDeleteAsync(ct);

        _logger.LogInformation("Configuración de Enable Banking borrada para {UsuarioId}", usuarioId);
        return Result.Success();
    }

    // ---------------------------------------------------------------- Bancos y conexiones

    public async Task<Result<IReadOnlyList<BancoDisponible>>> GetBancosAsync(Guid usuarioId, string pais, CancellationToken ct = default)
    {
        var credenciales = await CredencialesAsync(usuarioId, ct);
        if (credenciales is null) return Result.Failure<IReadOnlyList<BancoDisponible>>(BancaErrors.NoConfigurada);

        var bancos = await LlamarAsync(() => _client.GetBancosAsync(credenciales, pais.ToUpperInvariant(), ct));
        if (bancos.IsFailure) return Result.Failure<IReadOnlyList<BancoDisponible>>(bancos.Error);

        return Result.Success<IReadOnlyList<BancoDisponible>>(bancos.Value
            .Select(b => new BancoDisponible(b.Nombre, b.Pais, b.Logo, b.MaxSegundosConsentimiento is { } s ? (int)(s / 86400) : null))
            .OrderBy(b => b.Nombre)
            .ToList());
    }

    public async Task<Result<AutorizacionBanco>> IniciarConexionAsync(Guid usuarioId, string banco, string pais, CancellationToken ct = default)
    {
        var credenciales = await CredencialesAsync(usuarioId, ct);
        if (credenciales is null) return Result.Failure<AutorizacionBanco>(BancaErrors.NoConfigurada);
        pais = pais.ToUpperInvariant();

        var bancos = await LlamarAsync(() => _client.GetBancosAsync(credenciales, pais, ct));
        if (bancos.IsFailure) return Result.Failure<AutorizacionBanco>(bancos.Error);
        var aspsp = bancos.Value.FirstOrDefault(b => b.Nombre.Equals(banco, StringComparison.OrdinalIgnoreCase));
        if (aspsp is null) return Result.Failure<AutorizacionBanco>(BancaErrors.BancoNoDisponible);

        // El máximo que permite el banco (un minuto de margen para que no lo rechace por segundos).
        var validaHasta = DateTimeOffset.UtcNow.AddSeconds((aspsp.MaxSegundosConsentimiento ?? DiasPrimeraLectura * 86400L) - 60);
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

        await _db.BancaAutorizaciones.Where(a => a.UsuarioId == usuarioId && a.ExpiraEn < DateTime.UtcNow).ExecuteDeleteAsync(ct);
        _db.BancaAutorizaciones.Add(new BancaAutorizacionRecord
        {
            State = state, UsuarioId = usuarioId, Banco = aspsp.Nombre, Pais = aspsp.Pais, ExpiraEn = DateTime.UtcNow + VidaState
        });
        await _db.SaveChangesAsync(ct);

        var url = await LlamarAsync(() => _client.IniciarAutorizacionAsync(credenciales, aspsp.Nombre, aspsp.Pais, validaHasta, UrlRetorno(), state, ct));
        return url.IsFailure ? Result.Failure<AutorizacionBanco>(url.Error) : Result.Success(new AutorizacionBanco(url.Value));
    }

    public async Task<Result<ConexionBancaria>> CompletarConexionAsync(Guid usuarioId, string code, string state, CancellationToken ct = default)
    {
        var autorizacion = await _db.BancaAutorizaciones.FirstOrDefaultAsync(a => a.State == state, ct);
        // De otro usuario, inexistente o caducado: mismo error, sin dar pistas.
        if (autorizacion is null || autorizacion.UsuarioId != usuarioId || autorizacion.ExpiraEn < DateTime.UtcNow)
            return Result.Failure<ConexionBancaria>(BancaErrors.EstadoNoValido);

        _db.BancaAutorizaciones.Remove(autorizacion); // un solo uso
        await _db.SaveChangesAsync(ct);

        var credenciales = await CredencialesAsync(usuarioId, ct);
        if (credenciales is null) return Result.Failure<ConexionBancaria>(BancaErrors.NoConfigurada);

        var sesion = await LlamarAsync(() => _client.CrearSesionAsync(credenciales, code, ct));
        if (sesion.IsFailure) return Result.Failure<ConexionBancaria>(sesion.Error);

        var conexion = new BancaConexionRecord
        {
            Id = Guid.NewGuid(),
            UsuarioId = usuarioId,
            SessionId = sesion.Value.SessionId,
            Banco = string.IsNullOrEmpty(sesion.Value.Banco) ? autorizacion.Banco : sesion.Value.Banco,
            Pais = string.IsNullOrEmpty(sesion.Value.Pais) ? autorizacion.Pais : sesion.Value.Pais,
            ValidaHasta = sesion.Value.ValidaHasta.UtcDateTime,
            Cuentas = sesion.Value.Cuentas.Select(c => new BancaCuentaRecord
            {
                Id = Guid.NewGuid(),
                UsuarioId = usuarioId,
                AccountUid = c.Uid,
                Nombre = c.Nombre,
                IbanEnmascarado = EnmascararIban(c.Iban),
                Moneda = c.Moneda
            }).ToList()
        };
        _db.BancaConexiones.Add(conexion);
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Conexión bancaria {ConexionId} creada para {UsuarioId} con {Cuentas} cuentas", conexion.Id, usuarioId, conexion.Cuentas.Count);

        // La primera lectura también va a Hangfire para que el callback de autorización no espere al banco.
        await SincronizarAsync(usuarioId, conexion.Id, ct);
        return Result.Success((await MapearAsync(usuarioId, [conexion], ct))[0]);
    }

    public async Task<Result<IReadOnlyList<ConexionBancaria>>> GetConexionesAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var conexiones = await _db.BancaConexiones.AsNoTracking().Include(c => c.Cuentas)
            .Where(c => c.UsuarioId == usuarioId).OrderBy(c => c.Banco).ToListAsync(ct);
        return Result.Success<IReadOnlyList<ConexionBancaria>>(await MapearAsync(usuarioId, conexiones, ct));
    }

    public async Task<Result<SincronizacionEstado>> SincronizarAsync(Guid usuarioId, Guid conexionId, CancellationToken ct = default)
    {
        var ahora = DateTime.UtcNow;
        var conexion = await _db.BancaConexiones.AsNoTracking().Include(c => c.Cuentas)
            .FirstOrDefaultAsync(c => c.Id == conexionId && c.UsuarioId == usuarioId, ct);
        if (conexion is null) return Result.Failure<SincronizacionEstado>(BancaErrors.NoEncontrado);
        if (conexion.Caducada || conexion.ValidaHasta <= ahora)
            return Result.Failure<SincronizacionEstado>(BancaErrors.ConexionCaducada);

        if (EstaEnCurso(conexion.EstadoSincronizacion))
            return Result.Success(MapearEstadoSincronizacion(conexion));

        if (conexion.SincronizacionBloqueadaHasta > ahora)
            return Result.Failure<SincronizacionEstado>(BancaErrors.LimiteBancoAlcanzado);

        if (conexion.UltimaSincronizacion > ahora - EntreSincronizacionesManuales)
            return Result.Failure<SincronizacionEstado>(BancaErrors.SincronizacionReciente);

        if (await CredencialesAsync(usuarioId, ct) is null)
            return Result.Failure<SincronizacionEstado>(BancaErrors.NoConfigurada);

        var fechaLimite = ahora - EntreSincronizacionesManuales;
        var encolada = await _db.BancaConexiones
            .Where(c => c.Id == conexionId && c.UsuarioId == usuarioId && !c.Caducada && c.ValidaHasta > ahora
                && c.EstadoSincronizacion != BancaConexionRecord.EstadoSincronizacionPendiente
                && c.EstadoSincronizacion != BancaConexionRecord.EstadoSincronizacionEnCurso
                && (c.SincronizacionBloqueadaHasta == null || c.SincronizacionBloqueadaHasta <= ahora)
                && (c.UltimaSincronizacion == null || c.UltimaSincronizacion <= fechaLimite))
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.EstadoSincronizacion, BancaConexionRecord.EstadoSincronizacionPendiente)
                .SetProperty(c => c.SincronizacionIniciadaEn, ahora)
                .SetProperty(c => c.SincronizacionFinalizadaEn, (DateTime?)null)
                .SetProperty(c => c.SincronizacionNuevos, (int?)null)
                .SetProperty(c => c.Error, (string?)null), ct);

        if (encolada == 0)
        {
            var actual = await _db.BancaConexiones.AsNoTracking().Include(c => c.Cuentas)
                .FirstOrDefaultAsync(c => c.Id == conexionId && c.UsuarioId == usuarioId, ct);
            if (actual is null) return Result.Failure<SincronizacionEstado>(BancaErrors.NoEncontrado);
            if (EstaEnCurso(actual.EstadoSincronizacion))
                return Result.Success(MapearEstadoSincronizacion(actual));
            if (actual.Caducada || actual.ValidaHasta <= DateTime.UtcNow)
                return Result.Failure<SincronizacionEstado>(BancaErrors.ConexionCaducada);
            if (actual.SincronizacionBloqueadaHasta > DateTime.UtcNow)
                return Result.Failure<SincronizacionEstado>(BancaErrors.LimiteBancoAlcanzado);
            return Result.Failure<SincronizacionEstado>(BancaErrors.SincronizacionReciente);
        }

        try
        {
            var jobId = _backgroundJobs.Enqueue<IBancaService>(service =>
                service.EjecutarSincronizacionEnSegundoPlanoAsync(usuarioId, conexionId, CancellationToken.None));
            if (jobId is null)
                throw new InvalidOperationException("Hangfire canceló la creación del trabajo de sincronización.");
        }
        catch (Exception ex) when (ex is BackgroundJobClientException or InvalidOperationException)
        {
            _logger.LogError(ex, "No se pudo encolar la sincronización bancaria {ConexionId}", conexionId);
            await _db.BancaConexiones.Where(c => c.Id == conexionId && c.UsuarioId == usuarioId
                    && c.EstadoSincronizacion == BancaConexionRecord.EstadoSincronizacionPendiente)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.EstadoSincronizacion, BancaConexionRecord.EstadoSincronizacionFallida)
                    .SetProperty(c => c.SincronizacionFinalizadaEn, DateTime.UtcNow)
                    .SetProperty(c => c.Error, "No se pudo poner la sincronización en cola."), CancellationToken.None);
            return Result.Failure<SincronizacionEstado>(BancaErrors.SincronizacionNoDisponible);
        }

        return await GetSincronizacionAsync(usuarioId, conexionId, ct);
    }

    public async Task<Result<SincronizacionEstado>> GetSincronizacionAsync(Guid usuarioId, Guid conexionId, CancellationToken ct = default)
    {
        var conexion = await _db.BancaConexiones.AsNoTracking().Include(c => c.Cuentas)
            .FirstOrDefaultAsync(c => c.Id == conexionId && c.UsuarioId == usuarioId, ct);
        if (conexion is null) return Result.Failure<SincronizacionEstado>(BancaErrors.NoEncontrado);

        var limite = DateTime.UtcNow - MaxAntiguedadEstadoEnCurso;
        if (EstaEnCurso(conexion.EstadoSincronizacion)
            && (conexion.SincronizacionIniciadaEn is null || conexion.SincronizacionIniciadaEn <= limite))
        {
            await _db.BancaConexiones
                .Where(c => c.Id == conexionId && c.UsuarioId == usuarioId
                    && (c.EstadoSincronizacion == BancaConexionRecord.EstadoSincronizacionPendiente
                        || c.EstadoSincronizacion == BancaConexionRecord.EstadoSincronizacionEnCurso)
                    && (c.SincronizacionIniciadaEn == null || c.SincronizacionIniciadaEn <= limite))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.EstadoSincronizacion, BancaConexionRecord.EstadoSincronizacionFallida)
                    .SetProperty(c => c.SincronizacionFinalizadaEn, DateTime.UtcNow)
                    .SetProperty(c => c.Error, "La sincronización superó el tiempo máximo o se interrumpió. Puedes volver a intentarlo."), ct);

            conexion = await _db.BancaConexiones.AsNoTracking().Include(c => c.Cuentas)
                .FirstOrDefaultAsync(c => c.Id == conexionId && c.UsuarioId == usuarioId, ct);
            if (conexion is null) return Result.Failure<SincronizacionEstado>(BancaErrors.NoEncontrado);
        }

        return Result.Success(MapearEstadoSincronizacion(conexion));
    }

    public async Task EjecutarSincronizacionEnSegundoPlanoAsync(Guid usuarioId, Guid conexionId, CancellationToken ct = default)
    {
        var iniciadaEn = DateTime.UtcNow;
        var iniciada = await _db.BancaConexiones
            .Where(c => c.Id == conexionId && c.UsuarioId == usuarioId
                && (c.EstadoSincronizacion == BancaConexionRecord.EstadoSincronizacionPendiente
                    || c.EstadoSincronizacion == BancaConexionRecord.EstadoSincronizacionEnCurso))
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.EstadoSincronizacion, BancaConexionRecord.EstadoSincronizacionEnCurso)
                .SetProperty(c => c.SincronizacionIniciadaEn, iniciadaEn), ct);
        if (iniciada == 0) return;

        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(MaxDuracionSincronizacion);
        var workerCt = limite.Token;

        try
        {
            // AsTracking: fuera de Development el contexto es NoTracking por defecto y SaveChanges no guardaría nada.
            var conexion = await _db.BancaConexiones.AsTracking().Include(c => c.Cuentas)
                .FirstOrDefaultAsync(c => c.Id == conexionId && c.UsuarioId == usuarioId, workerCt);
            if (conexion is null) return;

            var credenciales = await CredencialesAsync(usuarioId, workerCt);
            if (credenciales is null)
            {
                await FinalizarSincronizacionFallidaAsync(usuarioId, conexionId, "No se encontró la configuración bancaria.", CancellationToken.None);
                return;
            }

            if (conexion.Caducada || conexion.ValidaHasta <= DateTime.UtcNow)
            {
                conexion.Caducada = true;
                conexion.Error = BancaErrors.ConexionCaducada.Message;
                await _db.SaveChangesAsync(workerCt);
                await FinalizarSincronizacionFallidaAsync(usuarioId, conexionId, conexion.Error, CancellationToken.None);
                return;
            }

            var nuevos = await SincronizarConexionAsync(conexion, credenciales, workerCt);
            conexion.EstadoSincronizacion = conexion.Error is null
                ? BancaConexionRecord.EstadoSincronizacionCompletada
                : BancaConexionRecord.EstadoSincronizacionFallida;
            conexion.SincronizacionFinalizadaEn = DateTime.UtcNow;
            conexion.SincronizacionNuevos = nuevos;
            await _db.SaveChangesAsync(workerCt);
        }
        catch (OperationCanceledException ex)
        {
            var motivo = ct.IsCancellationRequested
                ? "La sincronización se interrumpió. Puedes volver a intentarlo."
                : "La sincronización superó el tiempo máximo de 4 minutos. Puedes volver a intentarlo.";
            _logger.LogWarning(ex, "Sincronización bancaria cancelada para {ConexionId}: {Motivo}", conexionId, motivo);
            await FinalizarSincronizacionFallidaAsync(usuarioId, conexionId, motivo, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Falló la sincronización bancaria en segundo plano para {ConexionId}", conexionId);
            await FinalizarSincronizacionFallidaAsync(usuarioId, conexionId,
                "No se pudo completar la sincronización. Inténtalo de nuevo más tarde.", CancellationToken.None);
        }
    }

    public async Task<Result> BorrarConexionAsync(Guid usuarioId, Guid conexionId, CancellationToken ct = default)
    {
        var conexion = await _db.BancaConexiones.AsNoTracking().FirstOrDefaultAsync(c => c.Id == conexionId && c.UsuarioId == usuarioId, ct);
        if (conexion is null) return Result.Failure(BancaErrors.NoEncontrado);

        if (await CredencialesAsync(usuarioId, ct) is { } credenciales)
            await RevocarAsync(credenciales, conexion.SessionId, ct);

        // Borrado explícito (no depende de las FK en cascada). Los gastos/ingresos ya creados no se tocan.
        var cuentas = _db.BancaCuentas.Where(c => c.ConexionId == conexionId).Select(c => c.Id);
        await _db.BancaMovimientos.Where(m => cuentas.Contains(m.CuentaBancoId)).ExecuteDeleteAsync(ct);
        await _db.BancaCuentas.Where(c => c.ConexionId == conexionId).ExecuteDeleteAsync(ct);
        await _db.BancaConexiones.Where(c => c.Id == conexionId).ExecuteDeleteAsync(ct);

        _logger.LogInformation("Conexión bancaria {ConexionId} borrada", conexionId);
        return Result.Success();
    }

    public async Task<Result> VincularCuentaAsync(Guid usuarioId, Guid cuentaBancoId, Guid? cuentaKashId, CancellationToken ct = default)
    {
        var cuenta = await _db.BancaCuentas.AsTracking().FirstOrDefaultAsync(c => c.Id == cuentaBancoId && c.UsuarioId == usuarioId, ct);
        if (cuenta is null) return Result.Failure(BancaErrors.NoEncontrado);

        if (cuentaKashId is { } id)
        {
            var cuentaId = CuentaId.CreateFromDatabase(id);
            var usuario = UsuarioId.CreateFromDatabase(usuarioId);
            if (!await _db.Set<Cuenta>().AnyAsync(c => c.Id == cuentaId && c.UsuarioId == usuario, ct))
                return Result.Failure(BancaErrors.NoEncontrado);
        }

        cuenta.CuentaKashId = cuentaKashId;
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ---------------------------------------------------------------- Sincronización

    /// <summary>
    /// Job horario: sincroniza las conexiones a las que ya les toca (ver <see cref="CalcularProximaSincronizacion"/>).
    /// Cada conexión lleva su propio ritmo de 6 horas, así que en total son como mucho 4 lecturas al día por
    /// conexión, que es lo que permiten los bancos. Pasa por el mismo estado que la sincronización manual
    /// (pendiente → en_curso → completada/fallida), de modo que nunca coincide con una manual.
    /// </summary>
    public async Task SincronizarTodasAsync(CancellationToken ct = default)
    {
        var ahora = DateTime.UtcNow;
        var limite = ahora - EntreSincronizacionesManuales;
        var candidatas = await _db.BancaConexiones.AsNoTracking()
            .Where(c => !c.Caducada && c.ValidaHasta > ahora
                && c.EstadoSincronizacion != BancaConexionRecord.EstadoSincronizacionPendiente
                && c.EstadoSincronizacion != BancaConexionRecord.EstadoSincronizacionEnCurso
                && (c.SincronizacionBloqueadaHasta == null || c.SincronizacionBloqueadaHasta <= ahora)
                && (c.UltimaSincronizacion == null || c.UltimaSincronizacion <= limite)
                // Tras un fallo se espera también 6 horas para no gastar accesos reintentando cada hora.
                && (c.EstadoSincronizacion != BancaConexionRecord.EstadoSincronizacionFallida
                    || c.SincronizacionIniciadaEn == null || c.SincronizacionIniciadaEn <= limite)
                && c.Cuentas.Any(x => x.CuentaKashId != null))
            .Select(c => new { c.Id, c.UsuarioId })
            .ToListAsync(ct);

        var sincronizadas = 0;
        foreach (var c in candidatas)
        {
            // Reserva atómica: si entretanto el usuario lanzó una manual, esta se salta.
            var reservada = await _db.BancaConexiones
                .Where(x => x.Id == c.Id
                    && x.EstadoSincronizacion != BancaConexionRecord.EstadoSincronizacionPendiente
                    && x.EstadoSincronizacion != BancaConexionRecord.EstadoSincronizacionEnCurso
                    && (x.UltimaSincronizacion == null || x.UltimaSincronizacion <= limite))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.EstadoSincronizacion, BancaConexionRecord.EstadoSincronizacionPendiente)
                    .SetProperty(x => x.SincronizacionIniciadaEn, ahora)
                    .SetProperty(x => x.SincronizacionFinalizadaEn, (DateTime?)null)
                    .SetProperty(x => x.SincronizacionNuevos, (int?)null)
                    .SetProperty(x => x.Error, (string?)null), ct);
            if (reservada == 0) continue;

            await EjecutarSincronizacionEnSegundoPlanoAsync(c.UsuarioId, c.Id, ct);
            _db.ChangeTracker.Clear();
            sincronizadas++;
        }

        _logger.LogInformation("Sincronización bancaria programada: {Sincronizadas} de {Candidatas} conexiones",
            sincronizadas, candidatas.Count);
    }

    /// <summary>
    /// Cuándo hará el job horario la siguiente lectura: 6 horas después de la última correcta (o del último fallo),
    /// o cuando acabe el bloqueo por límite del banco, redondeado a la siguiente hora en punto, que es cuando corre
    /// el job. Null si no habrá sincronización automática (caducada o sin cuentas vinculadas).
    /// </summary>
    internal static DateTime? CalcularProximaSincronizacion(BancaConexionRecord c, DateTime ahora)
    {
        if (c.Caducada || c.ValidaHasta <= ahora || !c.Cuentas.Any(x => x.CuentaKashId is not null))
            return null;

        var cuando = ahora;
        if (c.UltimaSincronizacion is { } ultima && ultima + EntreSincronizacionesManuales > cuando)
            cuando = ultima + EntreSincronizacionesManuales;
        if (c.EstadoSincronizacion == BancaConexionRecord.EstadoSincronizacionFallida
            && c.SincronizacionIniciadaEn is { } fallo && fallo + EntreSincronizacionesManuales > cuando)
            cuando = fallo + EntreSincronizacionesManuales;
        if (c.SincronizacionBloqueadaHasta is { } bloqueo && bloqueo > cuando)
            cuando = bloqueo;

        var enPunto = new DateTime(cuando.Year, cuando.Month, cuando.Day, cuando.Hour, 0, 0, DateTimeKind.Utc);
        var proxima = enPunto < cuando ? enPunto.AddHours(1) : enPunto;
        return proxima > c.ValidaHasta ? null : proxima;
    }

    /// <summary>
    /// Saldo y movimientos BOOK solo de las cuentas vinculadas a Kash (desde la última lectura menos 3 días de
    /// margen, o los últimos 90 días la primera vez): cada llamada gasta accesos del límite diario del banco.
    /// Los errores quedan en la conexión, no se propagan.
    /// </summary>
    private async Task<int> SincronizarConexionAsync(BancaConexionRecord conexion, EnableBankingCredenciales credenciales, CancellationToken ct)
    {
        var inicio = DateTime.UtcNow;
        var nuevos = 0;
        var vinculadas = conexion.Cuentas.Where(c => c.CuentaKashId is not null).ToList();
        if (vinculadas.Count == 0)
        {
            // Sin llamar al banco y sin tocar UltimaSincronizacion: así se puede sincronizar nada más vincular.
            conexion.Error = null;
            _logger.LogInformation("Conexión {ConexionId} sin cuentas vinculadas: no se consulta al banco", conexion.Id);
            return 0;
        }

        try
        {
            foreach (var cuenta in vinculadas)
            {
                if (await _client.GetSaldoAsync(credenciales, cuenta.AccountUid, ct) is { } saldo)
                {
                    cuenta.SaldoBanco = saldo.Importe;
                    cuenta.FechaSaldo = (saldo.Fecha ?? DateTimeOffset.UtcNow).UtcDateTime;
                }

                var desde = DateOnly.FromDateTime(cuenta.UltimaLectura?.AddDays(-DiasMargen) ?? DateTime.UtcNow.AddDays(-DiasPrimeraLectura));
                var movimientos = await _client.GetMovimientosAsync(credenciales, cuenta.AccountUid, desde, ct);

                var claves = movimientos.Select(m => m.Clave).Distinct().ToList();
                var existentes = (await _db.BancaMovimientos.AsNoTracking()
                        .Where(m => m.CuentaBancoId == cuenta.Id && claves.Contains(m.ClaveExterna))
                        .Select(m => m.ClaveExterna).ToListAsync(ct))
                    .ToHashSet();

                // Aceptados y descartados siguen en la tabla: tampoco vuelven a entrar.
                foreach (var m in movimientos.Where(m => existentes.Add(m.Clave)))
                {
                    _db.BancaMovimientos.Add(new BancaMovimientoRecord
                    {
                        Id = Guid.NewGuid(),
                        UsuarioId = conexion.UsuarioId,
                        CuentaBancoId = cuenta.Id,
                        ClaveExterna = m.Clave,
                        Fecha = m.Fecha,
                        Descripcion = m.Descripcion,
                        Importe = Math.Abs(m.Importe),
                        EsGasto = m.Importe < 0,
                        FechaLectura = DateTime.UtcNow
                    });
                    nuevos++;
                }

                cuenta.UltimaLectura = DateTime.UtcNow;
            }

            conexion.Error = null;
            conexion.UltimaSincronizacion = DateTime.UtcNow;
        }
        catch (EnableBankingException ex) when (ex.SesionCaducada)
        {
            conexion.Caducada = true;
            _logger.LogInformation("Conexión bancaria {ConexionId} caducada ({Codigo})", conexion.Id, ex.Codigo);
        }
        catch (EnableBankingException ex) when (ex.LimiteExcedido)
        {
            // El contador del banco se reinicia a diario; 00:00 UTC cae siempre después de la medianoche española.
            conexion.SincronizacionBloqueadaHasta = DateTime.UtcNow.Date.AddDays(1);
            conexion.Error = BancaErrors.LimiteBancoAlcanzado.Message;
            _logger.LogWarning("Límite de accesos del banco alcanzado en la conexión {ConexionId} ({Codigo}); bloqueada hasta {Hasta:u}",
                conexion.Id, ex.Codigo, conexion.SincronizacionBloqueadaHasta);
        }
        catch (EnableBankingException ex)
        {
            conexion.Error = Recortar($"{ex.Codigo ?? $"HTTP {ex.Status}"}: {ex.Message}");
            _logger.LogWarning("Error sincronizando la conexión {ConexionId}: HTTP {Status} {Codigo}", conexion.Id, ex.Status, ex.Codigo);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            conexion.Error = "No se pudo contactar con Enable Banking.";
            _logger.LogWarning("Enable Banking no respondió al sincronizar la conexión {ConexionId}", conexion.Id);
        }

        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Conexión {ConexionId} sincronizada en {Ms} ms: {Nuevos} movimientos nuevos",
            conexion.Id, (DateTime.UtcNow - inicio).TotalMilliseconds, nuevos);
        return nuevos;
    }

    private static bool EstaEnCurso(string estado)
        => estado is BancaConexionRecord.EstadoSincronizacionPendiente or BancaConexionRecord.EstadoSincronizacionEnCurso;

    private static SincronizacionEstado MapearEstadoSincronizacion(BancaConexionRecord conexion)
        => new(conexion.EstadoSincronizacion, conexion.SincronizacionIniciadaEn, conexion.SincronizacionFinalizadaEn,
            conexion.SincronizacionNuevos, conexion.Error,
            conexion.SincronizacionBloqueadaHasta > DateTime.UtcNow
                ? DateTime.SpecifyKind(conexion.SincronizacionBloqueadaHasta.Value, DateTimeKind.Utc)
                : null,
            CalcularProximaSincronizacion(conexion, DateTime.UtcNow));

    private async Task FinalizarSincronizacionFallidaAsync(Guid usuarioId, Guid conexionId, string error, CancellationToken ct)
    {
        await _db.BancaConexiones.Where(c => c.Id == conexionId && c.UsuarioId == usuarioId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.EstadoSincronizacion, BancaConexionRecord.EstadoSincronizacionFallida)
                .SetProperty(c => c.SincronizacionFinalizadaEn, DateTime.UtcNow)
                .SetProperty(c => c.Error, error), ct);
    }

    // ---------------------------------------------------------------- Bandeja de pendientes

    public async Task<Result<IReadOnlyList<MovimientoBancoPendiente>>> GetPendientesAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var pendientes = await (
                from m in _db.BancaMovimientos
                join c in _db.BancaCuentas on m.CuentaBancoId equals c.Id
                join x in _db.BancaConexiones on c.ConexionId equals x.Id
                where m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente && c.CuentaKashId != null
                orderby m.Fecha descending
                select new { m.Id, m.Fecha, m.Descripcion, m.Importe, m.EsGasto, CuentaKashId = c.CuentaKashId!.Value, x.Banco })
            .AsNoTracking().ToListAsync(ct);

        var cuentasKash = await NombresCuentasKashAsync(usuarioId, ct);
        var lineas = pendientes
            .Where(p => cuentasKash.ContainsKey(p.CuentaKashId))
            .Select(p => new LineaPropuesta(
                p.Id.ToString(),
                new MovimientoImportDto(p.Fecha, p.Descripcion, p.Importe, p.EsGasto ? TipoMovimiento.Gasto : TipoMovimiento.Ingreso),
                cuentasKash[p.CuentaKashId].Nombre))
            .ToList();

        // Mismas reglas, clasificador y detector de duplicados que la previsualización de extractos.
        var propuestas = await _propuesta.ProponerAsync(usuarioId, lineas, new ValoresPorDefecto(), ct);
        var bancos = pendientes.ToDictionary(p => p.Id.ToString(), p => p.Banco);

        return Result.Success<IReadOnlyList<MovimientoBancoPendiente>>(propuestas
            .Select(p => new MovimientoBancoPendiente(
                p.Id, bancos[p.Id], p.Fecha, p.Descripcion, p.Importe, p.Tipo, p.CuentaNombre, p.CategoriaNombre,
                p.ConceptoNombre, p.FormaPagoNombre, p.ProveedorNombre, p.EsDuplicado, p.ReglaAplicada, p.ReglaPatron, p.SugerenciaOrigen))
            .ToList());
    }

    public async Task<Result<ImportarMovimientosResult>> ConfirmarPendientesAsync(
        Guid usuarioId, IReadOnlyList<MovimientoBancoConfirmar> items, CancellationToken ct = default)
    {
        var ids = items.Select(i => i.Id).ToList();
        var pendientes = await _db.BancaMovimientos.AsTracking()
            .Where(m => m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente && ids.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, ct);

        int gastos = 0, ingresos = 0, fallidos = 0;
        var errores = new List<MovimientoImportError>();
        var gastoIds = new List<Guid>();
        var ingresoIds = new List<Guid>();

        // Uno a uno con el mismo comando que POST /api/movimientos/confirmar, para saber cuál falla
        // y marcar como aceptados solo los que se han creado.
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!pendientes.TryGetValue(item.Id, out var pendiente))
            {
                fallidos++;
                errores.Add(new MovimientoImportError(i + 1, item.Id.ToString(), "El movimiento no está en tu bandeja."));
                continue;
            }

            var resultado = await _sender.Send(new ConfirmarMovimientosCommand([item.ComoConfirmar()]), ct);
            if (resultado.IsFailure || resultado.Value.Fallidos > 0)
            {
                fallidos++;
                errores.AddRange(resultado.IsFailure
                    ? [new MovimientoImportError(i + 1, item.Id.ToString(), resultado.Error.Message)]
                    : resultado.Value.Errores.Select(e => e with { Linea = i + 1, Contenido = item.Id.ToString() }));
                continue;
            }

            gastos += resultado.Value.GastosCreados;
            ingresos += resultado.Value.IngresosCreados;
            gastoIds.AddRange(resultado.Value.GastoIds ?? []);
            ingresoIds.AddRange(resultado.Value.IngresoIds ?? []);
            pendiente.Estado = BancaMovimientoRecord.EstadoAceptado;
        }

        await _db.SaveChangesAsync(ct);
        return Result.Success(new ImportarMovimientosResult(gastos, ingresos, 0, fallidos, errores, gastoIds, ingresoIds));
    }

    public async Task<Result<int>> DescartarPendientesAsync(Guid usuarioId, IReadOnlyList<Guid> ids, CancellationToken ct = default)
    {
        var descartados = await _db.BancaMovimientos
            .Where(m => m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente && ids.Contains(m.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Estado, BancaMovimientoRecord.EstadoDescartado), ct);
        return Result.Success(descartados);
    }

    // ---------------------------------------------------------------- Auxiliares

    private string UrlRetorno()
    {
        var baseUrl = _configuration["Kash:Frontend:BaseUrl"]
            ?? Environment.GetEnvironmentVariable("BASE_URL") // el mismo que usan los correos de registro
            ?? "http://localhost:4200";
        return $"{baseUrl.TrimEnd('/')}/cuentas/banco/retorno";
    }

    private async Task<EnableBankingCredenciales?> CredencialesAsync(Guid usuarioId, CancellationToken ct)
    {
        var config = await _db.BancaConfiguraciones.AsNoTracking().FirstOrDefaultAsync(c => c.UsuarioId == usuarioId, ct);
        if (config is null) return null;

        try
        {
            return new EnableBankingCredenciales(config.ApplicationId, _protector.Unprotect(config.ClavePrivadaCifrada));
        }
        catch (CryptographicException)
        {
            // Se perdió el anillo de claves de Data Protection: el usuario tiene que volver a subir la clave.
            _logger.LogError("No se pudo descifrar la clave de Enable Banking de {UsuarioId}", usuarioId);
            return null;
        }
    }

    private async Task RevocarAsync(EnableBankingCredenciales credenciales, string sessionId, CancellationToken ct)
    {
        try
        {
            await _client.CerrarSesionAsync(credenciales, sessionId, ct);
        }
        catch (Exception ex) when (ex is EnableBankingException or HttpRequestException)
        {
            // Si ya estaba caducada o el banco no responde, se borra igual en Kash.
            _logger.LogWarning("No se pudo revocar una sesión de Enable Banking: {Tipo}", ex.GetType().Name);
        }
    }

    /// <summary>Llamada a Enable Banking convertida en Result (error 502 para el controlador).</summary>
    private static async Task<Result<T>> LlamarAsync<T>(Func<Task<T>> llamada)
    {
        try
        {
            return Result.Success(await llamada());
        }
        catch (EnableBankingException ex)
        {
            return Result.Failure<T>(BancaErrors.ErrorBanco(Recortar($"{ex.Codigo ?? $"HTTP {ex.Status}"}: {ex.Message}")));
        }
        catch (HttpRequestException)
        {
            return Result.Failure<T>(BancaErrors.ErrorBanco("No se pudo contactar con Enable Banking."));
        }
    }

    private async Task<Dictionary<Guid, (string Nombre, decimal Saldo)>> NombresCuentasKashAsync(Guid usuarioId, CancellationToken ct)
    {
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        return (await _db.Set<Cuenta>().AsNoTracking().Where(c => c.UsuarioId == usuario)
                .Select(c => new { c.Id, c.Nombre, c.Saldo }).ToListAsync(ct))
            .ToDictionary(c => c.Id.Value, c => (c.Nombre.Value, c.Saldo.Valor));
    }

    private async Task<List<ConexionBancaria>> MapearAsync(Guid usuarioId, List<BancaConexionRecord> conexiones, CancellationToken ct)
    {
        var cuentasKash = await NombresCuentasKashAsync(usuarioId, ct);
        var ahora = DateTime.UtcNow;

        return conexiones.Select(c => new ConexionBancaria(
                c.Id,
                c.Banco,
                DateTime.SpecifyKind(c.ValidaHasta, DateTimeKind.Utc),
                c.Caducada || c.ValidaHasta <= ahora ? "caducada"
                    : c.Error is not null ? "error"
                    : c.ValidaHasta - ahora <= AvisoCaducidad ? "caduca_pronto"
                    : "activa",
                c.UltimaSincronizacion is { } u ? DateTime.SpecifyKind(u, DateTimeKind.Utc) : null,
                c.Error,
                c.Cuentas.OrderBy(x => x.Nombre).Select(x =>
                {
                    var kash = x.CuentaKashId is { } id && cuentasKash.TryGetValue(id, out var k) ? k : default;
                    return new CuentaBancaria(
                        x.Id, x.Nombre, x.IbanEnmascarado, x.Moneda, x.SaldoBanco,
                        x.FechaSaldo is { } f ? DateTime.SpecifyKind(f, DateTimeKind.Utc) : null,
                        kash.Nombre is null ? null : x.CuentaKashId, kash.Nombre, kash.Nombre is null ? null : kash.Saldo);
                }).ToList(),
                CalcularProximaSincronizacion(c, ahora)))
            .ToList();
    }

    /// <summary>"ES1221001234561234567890" → "ES12 **** **** **** 7890". Nunca sale el IBAN completo.</summary>
    internal static string? EnmascararIban(string? iban)
    {
        if (string.IsNullOrWhiteSpace(iban)) return null;
        var limpio = iban.Replace(" ", "").ToUpperInvariant();
        return limpio.Length < 8 ? "****" : $"{limpio[..4]} **** **** **** {limpio[^4..]}";
    }

    private static string Recortar(string texto) => texto.Length > 500 ? texto[..500] : texto;
}
