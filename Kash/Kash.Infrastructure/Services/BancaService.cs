using Kash.Shared.Application.Dtos;
using Kash.Application.Interfaces.Repositories;
using System.Security.Cryptography;
using Hangfire;
using Kash.Application.Features.Banca;
using Kash.Application.Features.Programados;
using Kash.Application.Features.Traspasos.Commands;
using Kash.Application.Features.ReglasCategorizacion.Commands;
using Kash.Application.Features.Gastos.Commands;
using Kash.Application.Features.Ingresos.Commands;
using Kash.Application.Features.Movimientos.Commands.Confirm;
using Kash.Application.Features.Movimientos.Commands.Import.Models;
using Kash.Application.Features.Movimientos.Commands.Preview;
using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Domain.Errors;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SergioIzq.Application.Kernel.Services;
using SergioIzq.Domain.Kernel.Abstractions.Enums;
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
    private const int DiasParejaTraspaso = 2;
    private const int DiasEmparejado = 3;
    private const int DiasSinConfirmar = 5;
    private const int DiasRevisionSinConfirmar = 60;
    // Amplios porque aquí elige el usuario; el emparejado automático sigue siendo estricto.
    private const int DiasCandidato = 15;
    private const decimal MargenImporteCandidato = 0.20m;
    private const int MaxCandidatos = 10;
    private const int DiasAutomaticosRecientes = 7;
    /// <summary>Veces que un comercio tiene que estar clasificado igual para proponer (o crear) su regla.</summary>
    private const int VecesParaRegla = 2;
    private const decimal ToleranciaSaldo = 0.005m;

    private readonly KashDbContext _db;
    private readonly IEnableBankingClient _client;
    private readonly IDataProtector _protector;
    private readonly IConfiguration _configuration;
    private readonly ISender _sender;
    private readonly PropuestaMovimientos _propuesta;
    private readonly IBackgroundJobClient _backgroundJobs;
    private readonly ILogger<BancaService> _logger;
    private readonly ICacheService _cacheService;
    private readonly IMovimientoBulkCreator _bulkCreator;
    private readonly IReglaCategorizacionReadRepository _reglas;
    private readonly IPushService _push;
    private readonly IOcurrenciasProgramadoService _ocurrencias;

    public BancaService(
        KashDbContext db,
        IEnableBankingClient client,
        IDataProtectionProvider dataProtection,
        IConfiguration configuration,
        ISender sender,
        PropuestaMovimientos propuesta,
        IBackgroundJobClient backgroundJobs,
        ILogger<BancaService> logger,
        ICacheService cacheService,
        IMovimientoBulkCreator bulkCreator,
        IReglaCategorizacionReadRepository reglas,
        IPushService push,
        IOcurrenciasProgramadoService ocurrencias)
    {
        _push = push;
        _ocurrencias = ocurrencias;
        _cacheService = cacheService;
        _bulkCreator = bulkCreator;
        _reglas = reglas;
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
        return Result.Success(new ConfiguracionBanca(config is not null, config?.ApplicationId, config?.NombreAplicacion, UrlRetorno(), config?.AutoAceptar ?? false));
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
        return Result.Success(new ConfiguracionBanca(true, applicationId, nombre, UrlRetorno(), config.AutoAceptar));
    }

    public async Task<Result> SetAutoAceptarAsync(Guid usuarioId, bool activo, CancellationToken ct = default)
    {
        var n = await _db.BancaConfiguraciones.Where(c => c.UsuarioId == usuarioId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.AutoAceptar, activo), ct);
        return n > 0 ? Result.Success() : Result.Failure(BancaErrors.NoConfigurada);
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

            if (conexion.Error is null && nuevos > 0)
                await AvisarPendientesAsync(usuarioId, CancellationToken.None);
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

    public async Task<Result> VincularCuentaAsync(Guid usuarioId, Guid cuentaBancoId, Guid? cuentaKashId, DateTime? importarDesde = null, CancellationToken ct = default)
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

        if (cuenta.CuentaKashId != cuentaKashId)
        {
            cuenta.SaldoFijadoEn = null; // la siguiente lectura fija el saldo de la nueva cuenta con el del banco
            // Si la cuenta ya tiene su historial en Kash, por defecto solo entra lo nuevo.
            cuenta.ImportarDesde = importarDesde?.Date
                ?? (cuentaKashId is { } k && await TieneMovimientosAsync(k, ct) ? DateTime.UtcNow.Date : null);
        }
        else if (importarDesde is not null)
            cuenta.ImportarDesde = importarDesde.Value.Date;
        cuenta.CuentaKashId = cuentaKashId;
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Pone el saldo de la cuenta de Kash igual al último saldo leído del banco. Los movimientos de la bandeja
    /// con fecha hasta la de ese saldo se aceptarán sin moverlo (ya están dentro).
    /// </summary>
    public async Task<Result> AjustarSaldoAsync(Guid usuarioId, Guid cuentaBancoId, CancellationToken ct = default)
    {
        var cuenta = await _db.BancaCuentas.AsTracking().FirstOrDefaultAsync(c => c.Id == cuentaBancoId && c.UsuarioId == usuarioId, ct);
        if (cuenta is null) return Result.Failure(BancaErrors.NoEncontrado);
        if (!await FijarSaldoKashAsync(cuenta, ct)) return Result.Failure(BancaErrors.SinSaldoBanco);

        await _db.SaveChangesAsync(ct);
        await _cacheService.RemoveAsync($"list_version:Cuenta:{usuarioId}");
        return Result.Success();
    }

    /// <summary>Saldo de Kash = saldo del banco, y anota hasta qué fecha incluye movimientos. No guarda.</summary>
    private async Task<bool> FijarSaldoKashAsync(BancaCuentaRecord cuenta, CancellationToken ct, bool soloSiNuevaOCuadra = false)
    {
        if (cuenta.CuentaKashId is not { } kashId || cuenta.SaldoBanco is not { } saldo) return false;

        var id = CuentaId.CreateFromDatabase(kashId);
        var usuario = UsuarioId.CreateFromDatabase(cuenta.UsuarioId);
        var kash = await _db.Set<Cuenta>().AsTracking().FirstOrDefaultAsync(c => c.Id == id && c.UsuarioId == usuario, ct);
        if (kash is null) return false;
        // Una cuenta con historial y otro saldo no se pisa sin preguntar: la diferencia puede ser algo sin apuntar.
        if (soloSiNuevaOCuadra && Math.Abs(kash.Saldo.Valor - saldo) >= ToleranciaSaldo && await TieneMovimientosAsync(kashId, ct))
            return false;

        kash.FijarSaldo(saldo);
        cuenta.SaldoFijadoEn = cuenta.FechaSaldo ?? DateTime.UtcNow;
        return true;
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
        var saldoFijado = false;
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

                // Primera lectura desde que se vinculó: una cuenta nueva arranca con el saldo real del banco.
                if (cuenta.SaldoFijadoEn is null && await FijarSaldoKashAsync(cuenta, ct, soloSiNuevaOCuadra: true))
                    saldoFijado = true;

                var inicioLectura = cuenta.UltimaLectura?.AddDays(-DiasMargen) ?? DateTime.UtcNow.AddDays(-DiasPrimeraLectura);
                if (cuenta.ImportarDesde > inicioLectura) inicioLectura = cuenta.ImportarDesde.Value;
                var desde = DateOnly.FromDateTime(inicioLectura);
                var movimientos = await _client.GetMovimientosAsync(credenciales, cuenta.AccountUid, desde, ct);

                var claves = movimientos.Select(m => m.Clave).Distinct().ToList();
                var existentes = (await _db.BancaMovimientos.AsNoTracking()
                        .Where(m => m.CuentaBancoId == cuenta.Id && claves.Contains(m.ClaveExterna))
                        .Select(m => m.ClaveExterna).ToListAsync(ct))
                    .ToHashSet();

                // Provisionales que el banco ya no devuelve (contabilizados con otra clave o anulados): se quitan,
                // y si se habían aceptado, su gasto de Kash queda libre para emparejarse con el contabilizado.
                var provisionalesLeidas = movimientos.Where(m => m.Provisional).Select(m => m.Clave).ToHashSet();
                var inicioDia = inicioLectura.Date;
                var desaparecidas = await _db.BancaMovimientos.AsTracking()
                    .Where(m => m.CuentaBancoId == cuenta.Id && m.Provisional && m.Fecha >= inicioDia).ToListAsync(ct);
                _db.BancaMovimientos.RemoveRange(desaparecidas.Where(m => !provisionalesLeidas.Contains(m.ClaveExterna)));

                // Aceptados y descartados siguen en la tabla: tampoco vuelven a entrar.
                // Por si el banco ignora la fecha de inicio.
                foreach (var m in movimientos.Where(m => !(m.Fecha.Date < cuenta.ImportarDesde?.Date) && existentes.Add(m.Clave)))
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
                        FechaLectura = DateTime.UtcNow,
                        Provisional = m.Provisional,
                        Mcc = m.Mcc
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
        if (saldoFijado)
            await _cacheService.RemoveAsync($"list_version:Cuenta:{conexion.UsuarioId}");

        if (conexion.Error is null && !conexion.Caducada)
        {
            try
            {
                // Los programados esperados se cumplen siempre (no dependen del auto-aceptar); el resto, solo con él.
                if (await _db.BancaConfiguraciones.AnyAsync(c => c.UsuarioId == conexion.UsuarioId && c.AutoAceptar, ct))
                {
                    var creados = await AutoAceptarAsync(conexion.UsuarioId, ct);
                    _logger.LogInformation("Conexión {ConexionId}: {Creados} movimientos aceptados automáticamente", conexion.Id, creados);
                }
                else
                    await EmparejarPendientesAsync(conexion.UsuarioId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // La lectura ya está guardada: si falla esto, los movimientos se quedan en la bandeja.
                _logger.LogWarning(ex, "No se pudieron aceptar automáticamente los movimientos de la conexión {ConexionId}", conexion.Id);
            }
        }
        _logger.LogInformation("Conexión {ConexionId} sincronizada en {Ms} ms: {Nuevos} movimientos nuevos",
            conexion.Id, (DateTime.UtcNow - inicio).TotalMilliseconds, nuevos);
        return nuevos;
    }

    /// <summary>
    /// Notificación push "tienes N movimientos del banco por revisar" tras una lectura con novedades.
    /// Cuenta lo que queda en la bandeja (lo aceptado automáticamente ya no está). Un fallo aquí no afecta a la
    /// sincronización, que ya está guardada.
    /// </summary>
    private async Task AvisarPendientesAsync(Guid usuarioId, CancellationToken ct)
    {
        try
        {
            var pendientes = await (
                    from m in _db.BancaMovimientos
                    join c in _db.BancaCuentas on m.CuentaBancoId equals c.Id
                    where m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente && c.CuentaKashId != null
                    select m.Id)
                .CountAsync(ct);
            if (pendientes == 0) return;

            await _push.EnviarAsync(usuarioId, new NotificacionPush(
                pendientes == 1 ? "1 movimiento del banco por revisar" : $"{pendientes} movimientos del banco por revisar",
                "Revísalos para que tus cuentas y presupuestos estén al día.",
                "/movimientos/banco",
                "banco-pendientes",
                TipoAvisoPush.Banco), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "No se pudo enviar el aviso push de movimientos pendientes a {UsuarioId}", usuarioId);
        }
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
                select new { m.Id, m.Fecha, m.Descripcion, m.Importe, m.EsGasto, CuentaKashId = c.CuentaKashId!.Value, x.Banco, m.Provisional, m.Mcc, m.SinEncaje })
            .AsNoTracking().ToListAsync(ct);
        var provisionales = pendientes.Where(p => p.Provisional).Select(p => p.Id.ToString()).ToHashSet();
        // «¿Es <programado>?»: lo que podría ser una ocurrencia esperada (salvo que el usuario ya dijera que no).
        var candidatos = await CandidatosPendientesAsync(usuarioId, pendientes.Where(p => !p.SinEncaje)
            .Select(p => (p.Id, new MovimientoBancoEncaje(p.CuentaKashId, p.EsGasto, p.Fecha, p.Importe, p.Descripcion))), ct);
        var mccs = pendientes.Where(p => p.Mcc is not null).ToDictionary(p => p.Id.ToString(), p => p.Mcc!);

        // Parejas salida/entrada entre dos cuentas tuyas: mismo importe y como mucho 2 días de diferencia.
        // ponytail: emparejado voraz O(n²) por la fecha más cercana; la bandeja tiene pocos cientos de filas.
        var parejas = new Dictionary<string, string>();
        foreach (var g in pendientes.Where(p => p.EsGasto))
        {
            var ingreso = pendientes
                .Where(i => !i.EsGasto && i.Importe == g.Importe && i.CuentaKashId != g.CuentaKashId
                    && !parejas.ContainsKey(i.Id.ToString()) && Math.Abs((i.Fecha.Date - g.Fecha.Date).TotalDays) <= DiasParejaTraspaso)
                .OrderBy(i => Math.Abs((i.Fecha.Date - g.Fecha.Date).TotalDays))
                .FirstOrDefault();
            if (ingreso is null) continue;
            parejas[g.Id.ToString()] = ingreso.Id.ToString();
            parejas[ingreso.Id.ToString()] = g.Id.ToString();
        }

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

        // Categorías del usuario, para proponer por MCC solo las que ya tiene.
        var categoriasUsuario = mccs.Count == 0 ? new Dictionary<string, string>() : await CategoriasUsuarioAsync(usuarioId, ct);
        var sinClasificar = new ValoresPorDefecto().CategoriaGastoNombre;
        var cuentaDe = pendientes.ToDictionary(p => p.Id.ToString(), p => p.CuentaKashId);
        var nombresCuentas = cuentasKash.ToDictionary(c => c.Key, c => c.Value.Nombre);

        return Result.Success<IReadOnlyList<MovimientoBancoPendiente>>(propuestas
            .Select(p =>
            {
                var esGasto = p.Tipo == "gasto";
                var contraparte = PatronBanco.Contraparte(p.Descripcion);
                // Sin regla ni historial: el tipo de comercio que manda el banco.
                var categoria = !p.ReglaAplicada && p.SugerenciaOrigen is null && esGasto && p.CategoriaNombre == sinClasificar
                    && mccs.TryGetValue(p.Id, out var mcc) && CategoriaMcc.Proponer(mcc, categoriasUsuario) is { } porMcc
                    ? porMcc
                    : p.CategoriaNombre;
                var pareja = parejas.GetValueOrDefault(p.Id);
                var mencionada = pareja is null && cuentaDe.TryGetValue(p.Id, out var propia)
                    ? PatronBanco.CuentaMencionada(p.Descripcion, propia, nombresCuentas) : null;
                return new MovimientoBancoPendiente(
                    p.Id, bancos[p.Id], p.Fecha, p.Descripcion, p.Importe, p.Tipo, p.CuentaNombre, categoria,
                    p.ConceptoNombre, p.FormaPagoNombre,
                    // El comercio que manda el banco es el proveedor, si no hay uno mejor.
                    p.ProveedorNombre ?? (esGasto ? contraparte : null),
                    p.EsDuplicado, p.ReglaAplicada, p.ReglaPatron, p.SugerenciaOrigen,
                    pareja, provisionales.Contains(p.Id), PatronBanco.Sugerido(p.Descripcion), contraparte,
                    mencionada, mencionada is { } m ? nombresCuentas[m] : null,
                    candidatos.GetValueOrDefault(Guid.Parse(p.Id)));
            })
            .ToList());
    }

    /// <summary>
    /// Acepta una salida y una entrada de dos cuentas vinculadas como un único traspaso (no cuenta como gasto
    /// ni como ingreso). Cada lado mueve el saldo de su cuenta salvo que ya esté dentro del saldo fijado del banco.
    /// </summary>
    public async Task<Result<Guid>> ConfirmarTraspasoAsync(Guid usuarioId, Guid gastoId, Guid ingresoId, CancellationToken ct = default)
    {
        var lados = await (
                from m in _db.BancaMovimientos.AsTracking()
                join c in _db.BancaCuentas on m.CuentaBancoId equals c.Id
                where m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente
                    && (m.Id == gastoId || m.Id == ingresoId) && c.CuentaKashId != null
                select new { Movimiento = m, KashId = c.CuentaKashId!.Value, c.SaldoFijadoEn })
            .ToListAsync(ct);
        var salida = lados.FirstOrDefault(l => l.Movimiento.Id == gastoId && l.Movimiento.EsGasto);
        var entrada = lados.FirstOrDefault(l => l.Movimiento.Id == ingresoId && !l.Movimiento.EsGasto);
        if (salida is null || entrada is null) return Result.Failure<Guid>(BancaErrors.NoEncontrado);
        if (salida.KashId == entrada.KashId || salida.Movimiento.Importe != entrada.Movimiento.Importe)
            return Result.Failure<Guid>(BancaErrors.NoEsTraspaso);

        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var ids = new[] { CuentaId.CreateFromDatabase(salida.KashId), CuentaId.CreateFromDatabase(entrada.KashId) };
        var cuentas = await _db.Set<Cuenta>().AsTracking().Where(c => ids.Contains(c.Id) && c.UsuarioId == usuario).ToListAsync(ct);
        var origen = cuentas.FirstOrDefault(c => c.Id.Value == salida.KashId);
        var destino = cuentas.FirstOrDefault(c => c.Id.Value == entrada.KashId);
        if (origen is null || destino is null) return Result.Failure<Guid>(BancaErrors.NoEncontrado);

        var importe = Cantidad.CreateFromDatabase(salida.Movimiento.Importe);
        var traspaso = Traspaso.Create(origen.Id, destino.Id, importe, FechaRegistro.CreateFromDatabase(salida.Movimiento.Fecha.Date),
            usuario, new Descripcion(salida.Movimiento.Descripcion));
        // El saldo se aplica aquí, lado a lado, según la regla del saldo fijado (sin el evento, que movería los dos).
        traspaso.ClearDomainEvents();
        if (!(salida.Movimiento.Fecha.Date <= salida.SaldoFijadoEn?.Date)) origen.Retirar(importe);
        if (!(entrada.Movimiento.Fecha.Date <= entrada.SaldoFijadoEn?.Date)) destino.Depositar(importe);

        _db.Add(traspaso);
        salida.Movimiento.Estado = BancaMovimientoRecord.EstadoAceptado;
        entrada.Movimiento.Estado = BancaMovimientoRecord.EstadoAceptado;
        salida.Movimiento.MovimientoKashId = traspaso.Id.Value;
        entrada.Movimiento.MovimientoKashId = traspaso.Id.Value;
        await _db.SaveChangesAsync(ct);
        await _cacheService.RemoveAsync($"list_version:Traspaso:{usuarioId}");
        await _cacheService.RemoveAsync($"list_version:Cuenta:{usuarioId}");
        return Result.Success(traspaso.Id.Value);
    }

    /// <summary>
    /// Marca como "emparejados" los pendientes que ya están en Kash: mismo tipo e importe en la cuenta vinculada con
    /// como mucho 3 días de diferencia (la descripción del banco casi nunca coincide con la apuntada a mano).
    /// Cada movimiento de Kash se empareja una sola vez; los traspasos cuentan como salida en origen y entrada en destino.
    /// </summary>
    public async Task<Result<IReadOnlyList<MovimientoBancoResumen>>> EmparejarPendientesAsync(Guid usuarioId, CancellationToken ct = default)
    {
        // Primero lo ya registrado a mano (así un recibo apuntado a mano no se crea otra vez); luego los programados esperados.
        var registrados = await EmparejarRegistradosAsync(usuarioId, ct);
        var encajados = await EncajarEsperadosAsync(usuarioId, registrados.Select(r => r.Id).ToList(), ct);
        return Result.Success<IReadOnlyList<MovimientoBancoResumen>>([.. registrados, .. encajados]);
    }

    private async Task<List<MovimientoBancoResumen>> EmparejarRegistradosAsync(Guid usuarioId, CancellationToken ct)
    {
        var pendientes = await (
                from m in _db.BancaMovimientos.AsTracking()
                join c in _db.BancaCuentas on m.CuentaBancoId equals c.Id
                where m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente && c.CuentaKashId != null
                select new { Movimiento = m, KashId = c.CuentaKashId!.Value })
            .ToListAsync(ct);
        if (pendientes.Count == 0) return [];

        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var ids = pendientes.Select(p => CuentaId.CreateFromDatabase(p.KashId)).Distinct().ToList();
        var desde = pendientes.Min(p => p.Movimiento.Fecha).Date.AddDays(-DiasEmparejado);
        var hasta = pendientes.Max(p => p.Movimiento.Fecha).Date.AddDays(DiasEmparejado);
        var usados = (await _db.BancaMovimientos.AsNoTracking()
                .Where(m => m.UsuarioId == usuarioId && m.MovimientoKashId != null)
                .Select(m => new { Id = m.MovimientoKashId!.Value, m.EsGasto }).ToListAsync(ct))
            .Select(m => (m.Id, m.EsGasto)).ToHashSet();

        // ponytail: las fechas se filtran en memoria (FechaRegistro es un value object sin comparación en SQL);
        // trae todo el historial de esas cuentas. Si pesa, pasar esta consulta a Dapper con el rango de fechas.
        var gastos = await _db.Set<Gasto>().AsNoTracking().Where(g => g.UsuarioId == usuario && ids.Contains(g.CuentaId))
            .Select(g => new { g.Id, g.CuentaId, g.Fecha, g.Importe, g.ConceptoId }).ToListAsync(ct);
        var ingresos = await _db.Set<Ingreso>().AsNoTracking().Where(i => i.UsuarioId == usuario && ids.Contains(i.CuentaId))
            .Select(i => new { i.Id, i.CuentaId, i.Fecha, i.Importe, i.ConceptoId }).ToListAsync(ct);
        var traspasos = await _db.Set<Traspaso>().AsNoTracking()
            .Where(t => t.UsuarioId == usuario && (ids.Contains(t.CuentaOrigenId) || ids.Contains(t.CuentaDestinoId)))
            .Select(t => new { t.Id, t.CuentaOrigenId, t.CuentaDestinoId, t.Fecha, t.Importe }).ToListAsync(ct);

        var candidatos = gastos.Select(g => new CandidatoEmparejado(g.Id.Value, true, g.CuentaId.Value, g.Fecha.Valor.Date, g.Importe.Valor, g.ConceptoId.Value))
            .Concat(ingresos.Select(i => new CandidatoEmparejado(i.Id.Value, false, i.CuentaId.Value, i.Fecha.Valor.Date, i.Importe.Valor, i.ConceptoId.Value)))
            .Concat(traspasos.Select(t => new CandidatoEmparejado(t.Id.Value, true, t.CuentaOrigenId.Value, t.Fecha.Valor.Date, t.Importe.Valor)))
            .Concat(traspasos.Select(t => new CandidatoEmparejado(t.Id.Value, false, t.CuentaDestinoId.Value, t.Fecha.Valor.Date, t.Importe.Valor)))
            .Where(c => c.Fecha >= desde && c.Fecha <= hasta && !usados.Contains((c.Id, c.EsGasto)))
            .ToList();

        var nombres = await NombresCuentasKashAsync(usuarioId, ct);
        var emparejados = new List<MovimientoBancoResumen>();
        var conConcepto = new List<(BancaMovimientoRecord Movimiento, Guid ConceptoId)>();
        foreach (var p in pendientes.OrderBy(p => p.Movimiento.Fecha))
        {
            var m = p.Movimiento;
            var candidato = candidatos
                .Where(c => c.EsGasto == m.EsGasto && c.CuentaId == p.KashId && c.Importe == m.Importe
                    && Math.Abs((c.Fecha - m.Fecha.Date).TotalDays) <= DiasEmparejado)
                .OrderBy(c => Math.Abs((c.Fecha - m.Fecha.Date).TotalDays))
                .FirstOrDefault();
            if (candidato is null) continue;

            candidatos.Remove(candidato);
            m.Estado = BancaMovimientoRecord.EstadoEmparejado;
            m.MovimientoKashId = candidato.Id;
            if (candidato.ConceptoId is { } conceptoId) conConcepto.Add((m, conceptoId));
            emparejados.Add(new MovimientoBancoResumen(m.Id, m.Fecha, m.Descripcion, m.Importe, m.EsGasto ? "gasto" : "ingreso",
                nombres.TryGetValue(p.KashId, out var n) ? n.Nombre : ""));
        }

        // Cómo lo tenía clasificado el usuario: alimenta las sugerencias de reglas.
        if (conConcepto.Count > 0)
        {
            var clasificacion = await ClasificacionConceptosAsync(conConcepto.Select(c => c.ConceptoId).Distinct().ToList(), ct);
            foreach (var (movimiento, conceptoId) in conConcepto)
                if (clasificacion.TryGetValue(conceptoId, out var cl))
                    (movimiento.CategoriaNombre, movimiento.ConceptoNombre) = cl;
        }

        if (emparejados.Count > 0) await _db.SaveChangesAsync(ct);
        return emparejados;
    }

    // ---------------------------------------------------------------- Programados esperados

    /// <summary>
    /// Cumple las ocurrencias esperadas con los pendientes que encajan de forma segura (ver <see cref="EncajeProgramado"/>):
    /// crea el movimiento con la fecha y el importe del banco y la clasificación del programado. Los recién emparejados
    /// con un movimiento apuntado a mano solo dan la ocurrencia por cumplida (no se crea nada).
    /// </summary>
    private async Task<List<MovimientoBancoResumen>> EncajarEsperadosAsync(Guid usuarioId, IReadOnlyCollection<Guid> recienEmparejados, CancellationToken ct)
    {
        var programados = await _ocurrencias.ProgramadosEsperablesAsync(usuarioId, ct);
        if (programados.Count == 0) return [];
        var disponible = await _ocurrencias.DisponibilidadAsync(usuarioId, ct);
        var usadas = new HashSet<(string, Guid, DateTime)>();
        bool Libre(ProgramadoEsperable p, DateTime d) => !usadas.Contains((p.Tipo, p.Id, d)) && disponible(p, d);

        var filas = await (
                from m in _db.BancaMovimientos.AsNoTracking()
                join c in _db.BancaCuentas on m.CuentaBancoId equals c.Id
                where m.UsuarioId == usuarioId && c.CuentaKashId != null && !m.Provisional && !m.SinEncaje
                    && (m.Estado == BancaMovimientoRecord.EstadoPendiente && !m.SinAuto || recienEmparejados.Contains(m.Id))
                orderby m.Fecha
                select new { m.Id, m.Estado, m.MovimientoKashId, KashId = c.CuentaKashId!.Value, m.EsGasto, m.Fecha, m.Importe, m.Descripcion })
            .ToListAsync(ct);

        var encajados = new List<MovimientoBancoResumen>();
        foreach (var f in filas)
        {
            var mov = new MovimientoBancoEncaje(f.KashId, f.EsGasto, f.Fecha, f.Importe, f.Descripcion);
            var r = EncajeProgramado.Clasificar(mov, EncajeProgramado.Candidatas(mov, programados, Libre));
            if (r.Nivel != NivelEncaje.Seguro) continue;
            var c = r.Candidatas[0];

            if (f.Estado == BancaMovimientoRecord.EstadoEmparejado)
            {
                if (await ReservarOcurrenciaAsync(usuarioId, c, ct) is { } reservada)
                {
                    reservada.Fila.MovimientoKashId = f.MovimientoKashId;
                    reservada.Fila.BancaMovimientoId = f.Id;
                    await AprenderHuellaAsync(c.Programado, r.Huella, siempre: false, ct);
                    await _db.SaveChangesAsync(ct);
                    usadas.Add((c.Programado.Tipo, c.Programado.Id, c.FechaPrevista));
                }
                continue;
            }

            try
            {
                var cumplido = await CumplirAsync(usuarioId, f.Id, c, r.Huella, auto: true, aprenderSiempre: false, ct);
                if (cumplido.IsFailure) continue;
                usadas.Add((c.Programado.Tipo, c.Programado.Id, c.FechaPrevista));
                encajados.Add(cumplido.Value);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Se queda en la bandeja con la sugerencia; el resto sigue.
                _logger.LogWarning(ex, "No se pudo cumplir el programado {ProgramadoId} con el movimiento {MovimientoId}", c.Programado.Id, f.Id);
            }
        }
        return encajados;
    }

    public async Task<Result<Guid>> ConfirmarProgramadoAsync(Guid usuarioId, Guid movimientoBancoId, string tipo, Guid programadoId, DateTime fechaPrevista, CancellationToken ct = default)
    {
        var f = await (
                from m in _db.BancaMovimientos.AsNoTracking()
                join c in _db.BancaCuentas on m.CuentaBancoId equals c.Id
                where m.Id == movimientoBancoId && m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente && c.CuentaKashId != null
                select new { KashId = c.CuentaKashId!.Value, m.EsGasto, m.Fecha, m.Importe, m.Descripcion })
            .FirstOrDefaultAsync(ct);
        if (f is null) return Result.Failure<Guid>(BancaErrors.NoEncontrado);

        var programado = (await _ocurrencias.ProgramadosEsperablesAsync(usuarioId, ct)).FirstOrDefault(p => p.Tipo == tipo && p.Id == programadoId);
        if (programado is null) return Result.Failure<Guid>(BancaErrors.NoEncontrado);

        // Se vuelve a comprobar en el servidor: la ocurrencia sigue esperada y el movimiento es una de sus candidatas.
        var mov = new MovimientoBancoEncaje(f.KashId, f.EsGasto, f.Fecha, f.Importe, f.Descripcion);
        var disponible = await _ocurrencias.DisponibilidadAsync(usuarioId, ct);
        var candidata = EncajeProgramado.Candidatas(mov, [programado], disponible).FirstOrDefault(c => c.FechaPrevista == fechaPrevista.Date);
        if (candidata is null) return Result.Failure<Guid>(BancaErrors.ProgramadoNoEncaja);

        var cumplido = await CumplirAsync(usuarioId, movimientoBancoId, candidata, EncajeProgramado.Huella(f.Descripcion), auto: false, aprenderSiempre: true, ct);
        return cumplido.IsFailure ? Result.Failure<Guid>(cumplido.Error) : Result.Success(cumplido.Value.Id);
    }

    public async Task<Result> RechazarProgramadoAsync(Guid usuarioId, Guid movimientoBancoId, CancellationToken ct = default)
    {
        var filas = await _db.BancaMovimientos
            .Where(m => m.Id == movimientoBancoId && m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.SinEncaje, true), ct);
        return filas == 0 ? Result.Failure(BancaErrors.NoEncontrado) : Result.Success();
    }

    /// <summary>
    /// Cumple la ocurrencia con el pendiente: la reserva (si otro proceso se adelantó, no crea nada), crea el gasto,
    /// ingreso o traspaso con fecha e importe del banco y la clasificación del programado, y avisa «recibo recibido».
    /// Devuelve el resumen con el id del movimiento del banco.
    /// </summary>
    private async Task<Result<MovimientoBancoResumen>> CumplirAsync(Guid usuarioId, Guid movimientoBancoId, OcurrenciaCandidata c,
        string? huella, bool auto, bool aprenderSiempre, CancellationToken ct)
    {
        var lado = await (
                from m in _db.BancaMovimientos.AsTracking()
                join cb in _db.BancaCuentas on m.CuentaBancoId equals cb.Id
                where m.Id == movimientoBancoId && m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente && cb.CuentaKashId != null
                select new { Movimiento = m, KashId = cb.CuentaKashId!.Value, cb.SaldoFijadoEn })
            .FirstOrDefaultAsync(ct);
        if (lado is null) return Result.Failure<MovimientoBancoResumen>(BancaErrors.NoEncontrado);
        var mov = lado.Movimiento;
        var p = c.Programado;

        var reservada = await ReservarOcurrenciaAsync(usuarioId, c, ct);
        if (reservada is null) return Result.Failure<MovimientoBancoResumen>(BancaErrors.ProgramadoNoEncaja);

        // Como cualquier pendiente: no mueve el saldo si ya estaba dentro del saldo fijado del banco.
        var saldoIncluido = mov.Fecha.Date <= lado.SaldoFijadoEn?.Date;
        Guid? kashId;
        try
        {
            if (p.Tipo == TipoProgramado.Traspaso)
            {
                var (origen, destino) = (p.CuentaSalida!.Value, p.CuentaEntrada!.Value);
                var cuentas = await CuentasDelUsuarioAsync(usuarioId, [origen, destino], ct);
                if (cuentas.Count < 2) throw new InvalidOperationException("Las cuentas del traspaso programado ya no existen.");
                var descripcion = await DescripcionTraspasoProgramadoAsync(p.Id, ct);
                var traspaso = CrearTraspaso(cuentas[origen], cuentas[destino], Cantidad.CreateFromDatabase(mov.Importe), mov.Fecha,
                    descripcion ?? mov.Descripcion, usuarioId);
                var (delBanco, otra) = mov.EsGasto ? (origen, destino) : (destino, origen);
                if (!saldoIncluido) Mover(cuentas[delBanco], mov.EsGasto ? -mov.Importe : mov.Importe);
                // El otro lado se mueve ya; si también tiene banco, su movimiento se empareja después con este traspaso.
                Mover(cuentas[otra], mov.EsGasto ? mov.Importe : -mov.Importe);
                kashId = traspaso.Id.Value;
            }
            else
            {
                var datos = await DatosProgramadoAsync(p, ct)
                    ?? throw new InvalidOperationException("El programado ya no existe.");
                var resultado = await _bulkCreator.CrearAsync(usuarioId, [new MovimientoACrear(
                        p.Tipo == TipoProgramado.Gasto, mov.Importe, mov.Fecha, datos.Descripcion ?? mov.Descripcion,
                        datos.Categoria, datos.Concepto, datos.Cuenta, datos.FormaPago, datos.Proveedor, datos.PersonaId, datos.ClienteId)],
                    ct, aplicarSaldo: !saldoIncluido);
                if (resultado.Fallidos > 0) throw new InvalidOperationException("No se pudo crear el movimiento del programado.");
                kashId = (resultado.GastoIds ?? []).Concat(resultado.IngresoIds ?? []).FirstOrDefault();
                (mov.CategoriaNombre, mov.ConceptoNombre) = (Recortar200(datos.Categoria), Recortar200(datos.Concepto));
            }
        }
        catch
        {
            await LiberarOcurrenciaAsync(reservada, ct);
            throw;
        }

        mov.Estado = BancaMovimientoRecord.EstadoAceptado;
        mov.MovimientoKashId = kashId;
        mov.AceptadoAuto = auto;
        reservada.Fila.MovimientoKashId = kashId;
        reservada.Fila.BancaMovimientoId = mov.Id;
        reservada.Fila.FechaActualizacion = DateTime.UtcNow;
        await AprenderHuellaAsync(p, huella, aprenderSiempre, ct);
        await _db.SaveChangesAsync(ct);

        await _cacheService.RemoveAsync($"list_version:Cuenta:{usuarioId}");
        if (p.Tipo == TipoProgramado.Traspaso) await InvalidarTraspasosAsync(usuarioId);
        await _ocurrencias.AvisarRecibidoAsync(usuarioId, p, mov.Importe, mov.Fecha, ct);

        var nombres = await NombresCuentasKashAsync(usuarioId, ct);
        return Result.Success(new MovimientoBancoResumen(mov.Id, mov.Fecha, mov.Descripcion, mov.Importe, mov.EsGasto ? "gasto" : "ingreso",
            nombres.TryGetValue(lado.KashId, out var n) ? n.Nombre : ""));
    }

    private sealed record OcurrenciaReservada(ProgramadoOcurrenciaRecord Fila, bool Nueva);

    /// <summary>
    /// Pasa la ocurrencia a cumplida de forma atómica (de esperada, o creándola si aún no existía). Null si otro
    /// proceso ya la cumplió, venció o registró.
    /// </summary>
    private async Task<OcurrenciaReservada?> ReservarOcurrenciaAsync(Guid usuarioId, OcurrenciaCandidata c, CancellationToken ct)
    {
        var (tipo, id, fecha) = (c.Programado.Tipo, c.Programado.Id, c.FechaPrevista.Date);
        var cambiadas = await _db.ProgramadoOcurrencias
            .Where(o => o.TipoProgramado == tipo && o.ProgramadoId == id && o.FechaPrevista == fecha && o.Estado == ProgramadoOcurrenciaRecord.EstadoEsperada)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Estado, ProgramadoOcurrenciaRecord.EstadoCumplida)
                .SetProperty(o => o.FechaActualizacion, DateTime.UtcNow), ct);
        if (cambiadas == 1)
            return new OcurrenciaReservada(await _db.ProgramadoOcurrencias.AsTracking()
                .FirstAsync(o => o.TipoProgramado == tipo && o.ProgramadoId == id && o.FechaPrevista == fecha, ct), false);

        var (desde, hasta) = EncajeProgramado.Ventana(c.Programado.Frecuencia, fecha);
        var fila = new ProgramadoOcurrenciaRecord
        {
            Id = Guid.NewGuid(), UsuarioId = usuarioId, TipoProgramado = tipo, ProgramadoId = id, FechaPrevista = fecha,
            VentanaDesde = desde, VentanaHasta = hasta, Estado = ProgramadoOcurrenciaRecord.EstadoCumplida, FechaActualizacion = DateTime.UtcNow
        };
        var entrada = _db.ProgramadoOcurrencias.Add(fila);
        try
        {
            await _db.SaveChangesAsync(ct);
            return new OcurrenciaReservada(fila, true);
        }
        catch (DbUpdateException)
        {
            // Ya existía con otro estado (cumplida, vencida o creada): no está disponible.
            entrada.State = EntityState.Detached;
            return null;
        }
    }

    /// <summary>Deshace la reserva si no se pudo crear el movimiento: vuelve a esperada (o desaparece si la creó la reserva).</summary>
    private async Task LiberarOcurrenciaAsync(OcurrenciaReservada reservada, CancellationToken ct)
    {
        var id = reservada.Fila.Id;
        _db.Entry(reservada.Fila).State = EntityState.Detached;
        if (reservada.Nueva)
            await _db.ProgramadoOcurrencias.Where(o => o.Id == id).ExecuteDeleteAsync(ct);
        else
            await _db.ProgramadoOcurrencias.Where(o => o.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Estado, ProgramadoOcurrenciaRecord.EstadoEsperada), ct);
    }

    /// <summary>Guarda la huella en el programado si aún no tenía (o siempre, cuando la confirma el usuario).</summary>
    private async Task AprenderHuellaAsync(ProgramadoEsperable p, string? huella, bool siempre, CancellationToken ct)
    {
        if (huella is null || p.Huella == huella || (!siempre && p.Huella is not null)) return;
        switch (p.Tipo)
        {
            case TipoProgramado.Gasto:
                var gastoId = GastoProgramadoId.CreateFromDatabase(p.Id);
                (await _db.Set<GastoProgramado>().AsTracking().FirstOrDefaultAsync(g => g.Id == gastoId, ct))?.AprenderHuella(huella);
                break;
            case TipoProgramado.Ingreso:
                var ingresoId = IngresoProgramadoId.CreateFromDatabase(p.Id);
                (await _db.Set<IngresoProgramado>().AsTracking().FirstOrDefaultAsync(i => i.Id == ingresoId, ct))?.AprenderHuella(huella);
                break;
            default:
                var traspasoId = TraspasoProgramadoId.CreateFromDatabase(p.Id);
                (await _db.Set<TraspasoProgramado>().AsTracking().FirstOrDefaultAsync(t => t.Id == traspasoId, ct))?.AprenderHuella(huella);
                break;
        }
    }

    private sealed record DatosProgramado(string Categoria, string Concepto, string Cuenta, string FormaPago, string? Proveedor,
        Guid? PersonaId, Guid? ClienteId, string? Descripcion);

    /// <summary>Clasificación del gasto o ingreso programado, por nombre (como la espera el creador en bloque).</summary>
    private async Task<DatosProgramado?> DatosProgramadoAsync(ProgramadoEsperable p, CancellationToken ct)
    {
        Guid conceptoId, cuentaId, formaPagoId;
        Guid? proveedorId = null, personaId, clienteId = null;
        string? descripcion;
        if (p.Tipo == TipoProgramado.Gasto)
        {
            var id = GastoProgramadoId.CreateFromDatabase(p.Id);
            var g = await _db.Set<GastoProgramado>().AsNoTracking().Where(x => x.Id == id)
                .Select(x => new { x.ConceptoId, x.CuentaId, x.FormaPagoId, x.ProveedorId, x.PersonaId, x.Descripcion }).FirstOrDefaultAsync(ct);
            if (g is null) return null;
            (conceptoId, cuentaId, formaPagoId) = (g.ConceptoId.Value, g.CuentaId.Value, g.FormaPagoId.Value);
            (proveedorId, personaId, descripcion) = (g.ProveedorId?.Value, g.PersonaId?.Value, g.Descripcion?._Value);
        }
        else
        {
            var id = IngresoProgramadoId.CreateFromDatabase(p.Id);
            var i = await _db.Set<IngresoProgramado>().AsNoTracking().Where(x => x.Id == id)
                .Select(x => new { x.ConceptoId, x.CuentaId, x.FormaPagoId, x.ClienteId, x.PersonaId, x.Descripcion }).FirstOrDefaultAsync(ct);
            if (i is null) return null;
            (conceptoId, cuentaId, formaPagoId) = (i.ConceptoId.Value, i.CuentaId.Value, i.FormaPagoId.Value);
            (clienteId, personaId, descripcion) = (i.ClienteId?.Value, i.PersonaId?.Value, i.Descripcion?._Value);
        }

        var clasificacion = await ClasificacionConceptosAsync([conceptoId], ct);
        if (!clasificacion.TryGetValue(conceptoId, out var cl)) return null;
        var cuentaVo = CuentaId.CreateFromDatabase(cuentaId);
        var cuenta = await _db.Set<Cuenta>().AsNoTracking().Where(c => c.Id == cuentaVo).Select(c => c.Nombre).FirstOrDefaultAsync(ct);
        var formaPagoVo = FormaPagoId.CreateFromDatabase(formaPagoId);
        var formaPago = await _db.Set<FormaPago>().AsNoTracking().Where(fp => fp.Id == formaPagoVo).Select(fp => fp.Nombre).FirstOrDefaultAsync(ct);
        string? proveedor = null;
        if (proveedorId is { } prov)
        {
            var provVo = ProveedorId.CreateFromDatabase(prov);
            proveedor = (await _db.Set<Proveedor>().AsNoTracking().Where(x => x.Id == provVo).Select(x => x.Nombre).FirstOrDefaultAsync(ct)).Value;
        }
        return new DatosProgramado(cl.Categoria, cl.Concepto, cuenta.Value, formaPago.Value, proveedor, personaId, clienteId,
            string.IsNullOrWhiteSpace(descripcion) ? null : descripcion);
    }

    private async Task<string?> DescripcionTraspasoProgramadoAsync(Guid traspasoProgramadoId, CancellationToken ct)
    {
        var id = TraspasoProgramadoId.CreateFromDatabase(traspasoProgramadoId);
        var descripcion = await _db.Set<TraspasoProgramado>().AsNoTracking().Where(t => t.Id == id).Select(t => t.Descripcion).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(descripcion?._Value) ? null : descripcion.Value._Value;
    }

    /// <summary>Ocurrencias candidatas de cada pendiente (por id), para sugerirlas en la bandeja y apartarlas del auto-aceptar.</summary>
    private async Task<Dictionary<Guid, List<ProgramadoCandidato>>> CandidatosPendientesAsync(
        Guid usuarioId, IEnumerable<(Guid Id, MovimientoBancoEncaje Movimiento)> pendientes, CancellationToken ct)
    {
        var lista = pendientes.ToList();
        if (lista.Count == 0) return [];
        var programados = await _ocurrencias.ProgramadosEsperablesAsync(usuarioId, ct);
        if (programados.Count == 0) return [];
        var disponible = await _ocurrencias.DisponibilidadAsync(usuarioId, ct);
        var resultado = new Dictionary<Guid, List<ProgramadoCandidato>>();
        foreach (var (id, mov) in lista)
        {
            var r = EncajeProgramado.Clasificar(mov, EncajeProgramado.Candidatas(mov, programados, disponible));
            if (r.Nivel == NivelEncaje.SinCandidatas) continue;
            resultado[id] = r.Candidatas
                .Select(c => new ProgramadoCandidato(c.Programado.Tipo, c.Programado.Id, c.Programado.Nombre, c.FechaPrevista, c.Programado.Importe))
                .ToList();
        }
        return resultado;
    }

    private sealed record CandidatoEmparejado(Guid Id, bool EsGasto, Guid CuentaId, DateTime Fecha, decimal Importe, Guid? ConceptoId = null);

    /// <summary>¿La cuenta de Kash tiene ya gastos, ingresos o traspasos? (= el usuario la lleva a mano).</summary>
    private async Task<bool> TieneMovimientosAsync(Guid cuentaKashId, CancellationToken ct)
    {
        var id = CuentaId.CreateFromDatabase(cuentaKashId);
        return await _db.Set<Gasto>().AnyAsync(g => g.CuentaId == id, ct)
            || await _db.Set<Ingreso>().AnyAsync(i => i.CuentaId == id, ct)
            || await _db.Set<Traspaso>().AnyAsync(t => t.CuentaOrigenId == id || t.CuentaDestinoId == id, ct);
    }

    public async Task<Result<ImportarMovimientosResult>> ConfirmarPendientesAsync(
        Guid usuarioId, IReadOnlyList<MovimientoBancoConfirmar> items, CancellationToken ct = default, bool aprender = false)
    {
        var ids = items.Select(i => i.Id).ToList();
        var pendientes = await _db.BancaMovimientos.AsTracking()
            .Where(m => m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente && ids.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, ct);

        // Hasta qué fecha el saldo de cada cuenta de Kash ya incluye los movimientos del banco.
        var cuentasBanco = await _db.BancaCuentas.AsNoTracking()
            .Where(c => c.UsuarioId == usuarioId && c.CuentaKashId != null && c.SaldoFijadoEn != null)
            .ToDictionaryAsync(c => c.Id, c => (KashId: c.CuentaKashId!.Value, FijadoEn: c.SaldoFijadoEn!.Value), ct);
        var cuentasKash = cuentasBanco.Count > 0 ? await NombresCuentasKashAsync(usuarioId, ct) : [];

        int gastos = 0, ingresos = 0, fallidos = 0;
        var errores = new List<MovimientoImportError>();
        var gastoIds = new List<Guid>();
        var ingresoIds = new List<Guid>();

        // Uno a uno, para saber cuál falla y marcar como aceptados solo los que se han creado. Directo con el
        // creador en bloque (no con el comando): así también funciona en la sincronización en segundo plano.
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!pendientes.TryGetValue(item.Id, out var pendiente))
            {
                fallidos++;
                errores.Add(new MovimientoImportError(i + 1, item.Id.ToString(), "El movimiento no está en tu bandeja."));
                continue;
            }

            // Fecha del banco (no la editada) y solo si se queda en la cuenta vinculada: si el usuario lo
            // lleva a otra cuenta, el saldo fijado de esta no dice nada de aquella.
            // ponytail: compara por día; un movimiento del mismo día posterior a la lectura del saldo se tomaría
            // como incluido. Si pasa, "Ajustar al saldo del banco" lo corrige.
            var saldoYaIncluido = cuentasBanco.TryGetValue(pendiente.CuentaBancoId, out var cb)
                && pendiente.Fecha.Date <= cb.FijadoEn.Date
                && cuentasKash.TryGetValue(cb.KashId, out var kash)
                && string.Equals(kash.Nombre.Trim(), item.CuentaNombre?.Trim(), StringComparison.OrdinalIgnoreCase);

            var resultado = await _bulkCreator.CrearAsync(usuarioId, [new MovimientoACrear(
                    item.Tipo.Equals("gasto", StringComparison.OrdinalIgnoreCase), item.Importe, item.Fecha, item.Descripcion,
                    item.CategoriaNombre, item.ConceptoNombre, item.CuentaNombre, item.FormaPagoNombre, item.ProveedorNombre)],
                ct, aplicarSaldo: !saldoYaIncluido);
            if (resultado.Fallidos > 0)
            {
                fallidos++;
                errores.AddRange(resultado.Errores.Select(e => e with { Linea = i + 1, Contenido = item.Id.ToString() }));
                continue;
            }

            gastos += resultado.Gastos;
            ingresos += resultado.Ingresos;
            gastoIds.AddRange(resultado.GastoIds ?? []);
            ingresoIds.AddRange(resultado.IngresoIds ?? []);
            pendiente.Estado = BancaMovimientoRecord.EstadoAceptado;
            pendiente.CategoriaNombre = Recortar200(item.CategoriaNombre);
            pendiente.ConceptoNombre = Recortar200(item.ConceptoNombre);
            // Así el emparejado no lo toma por un movimiento apuntado a mano.
            pendiente.MovimientoKashId = (resultado.GastoIds ?? []).Concat(resultado.IngresoIds ?? []).FirstOrDefault();
        }

        await _db.SaveChangesAsync(ct);

        List<string>? reglasCreadas = null;
        if (aprender && gastos + ingresos > 0)
        {
            var patrones = items.Where(i => pendientes.TryGetValue(i.Id, out var m) && m.Estado == BancaMovimientoRecord.EstadoAceptado)
                .Select(i => PatronBanco.Sugerido(pendientes[i.Id].Descripcion)?.ToLowerInvariant())
                .Where(x => x is not null).Select(x => x!).ToHashSet();
            reglasCreadas = await AprenderReglasAsync(usuarioId, patrones, ct);
        }
        return Result.Success(new ImportarMovimientosResult(gastos, ingresos, 0, fallidos, errores, gastoIds, ingresoIds, reglasCreadas));
    }

    public async Task<Result<Guid>> ConfirmarTraspasoUnLadoAsync(Guid usuarioId, Guid movimientoBancoId, Guid cuentaKashId, bool otroLadoIncluido, CancellationToken ct = default)
    {
        var lado = await (
                from m in _db.BancaMovimientos.AsTracking()
                join c in _db.BancaCuentas on m.CuentaBancoId equals c.Id
                where m.Id == movimientoBancoId && m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente && c.CuentaKashId != null
                select new { Movimiento = m, KashId = c.CuentaKashId!.Value, c.SaldoFijadoEn })
            .FirstOrDefaultAsync(ct);
        if (lado is null) return Result.Failure<Guid>(BancaErrors.NoEncontrado);
        if (lado.KashId == cuentaKashId) return Result.Failure<Guid>(BancaErrors.NoEsTraspaso);

        var cuentas = await CuentasDelUsuarioAsync(usuarioId, [lado.KashId, cuentaKashId], ct);
        if (cuentas.Count < 2) return Result.Failure<Guid>(BancaErrors.NoEncontrado);
        var (vinculada, otra) = (cuentas[lado.KashId], cuentas[cuentaKashId]);
        var mov = lado.Movimiento;
        var importe = Cantidad.CreateFromDatabase(mov.Importe);

        var traspaso = CrearTraspaso(mov.EsGasto ? vinculada : otra, mov.EsGasto ? otra : vinculada, importe, mov.Fecha, mov.Descripcion, usuarioId);
        // Lado del banco: como cualquier pendiente, no mueve el saldo si ya estaba dentro del saldo fijado.
        if (!(mov.Fecha.Date <= lado.SaldoFijadoEn?.Date))
            Mover(vinculada, mov.EsGasto ? -mov.Importe : mov.Importe);
        // La otra cuenta (sin banco) recibe o pierde el dinero, salvo que su saldo ya lo refleje.
        if (!otroLadoIncluido)
            Mover(otra, mov.EsGasto ? mov.Importe : -mov.Importe);

        mov.Estado = BancaMovimientoRecord.EstadoAceptado;
        mov.MovimientoKashId = traspaso.Id.Value;
        await _db.SaveChangesAsync(ct);
        await InvalidarTraspasosAsync(usuarioId);
        return Result.Success(traspaso.Id.Value);
    }

    public async Task<Result<Guid>> ConvertirEnTraspasoAsync(Guid usuarioId, string tipo, Guid movimientoId, Guid cuentaKashId, bool otroLadoIncluido, CancellationToken ct = default)
    {
        var esGasto = string.Equals(tipo, "gasto", StringComparison.OrdinalIgnoreCase);
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var original = esGasto
            ? await _db.Set<Gasto>().AsNoTracking().Where(g => g.Id == GastoId.CreateFromDatabase(movimientoId) && g.UsuarioId == usuario)
                .Select(g => new { Cuenta = g.CuentaId.Value, g.Importe, g.Fecha, g.Descripcion }).FirstOrDefaultAsync(ct)
            : await _db.Set<Ingreso>().AsNoTracking().Where(i => i.Id == IngresoId.CreateFromDatabase(movimientoId) && i.UsuarioId == usuario)
                .Select(i => new { Cuenta = i.CuentaId.Value, i.Importe, i.Fecha, i.Descripcion }).FirstOrDefaultAsync(ct);
        if (original is null) return Result.Failure<Guid>(BancaErrors.NoEncontrado);
        if (original.Cuenta == cuentaKashId) return Result.Failure<Guid>(BancaErrors.NoEsTraspaso);
        if ((await CuentasDelUsuarioAsync(usuarioId, [original.Cuenta, cuentaKashId], ct)).Count < 2)
            return Result.Failure<Guid>(BancaErrors.NoEncontrado);

        // El borrado normal (a la papelera) revierte su efecto en el saldo de su cuenta.
        var borrado = esGasto
            ? await _sender.Send(new DeleteGastoCommand(movimientoId), ct)
            : await _sender.Send(new DeleteIngresoCommand(movimientoId), ct);
        if (borrado.IsFailure) return Result.Failure<Guid>(borrado.Error);

        var cuentas = await CuentasDelUsuarioAsync(usuarioId, [original.Cuenta, cuentaKashId], ct);
        var (suya, otra) = (cuentas[original.Cuenta], cuentas[cuentaKashId]);
        var traspaso = CrearTraspaso(esGasto ? suya : otra, esGasto ? otra : suya, original.Importe, original.Fecha.Valor,
            original.Descripcion?._Value, usuarioId);
        // Su cuenta vuelve a quedar como estaba (el dinero salió o entró igual, ahora como traspaso)...
        Mover(suya, esGasto ? -original.Importe.Valor : original.Importe.Valor);
        // ...y la otra recibe o pierde ese dinero, salvo que su saldo ya lo refleje.
        if (!otroLadoIncluido)
            Mover(otra, esGasto ? original.Importe.Valor : -original.Importe.Valor);

        // Si venía del banco, ese movimiento pasa a apuntar al traspaso (sigue "confirmado por el banco").
        foreach (var r in await _db.BancaMovimientos.AsTracking().Where(m => m.UsuarioId == usuarioId && m.MovimientoKashId == movimientoId).ToListAsync(ct))
            r.MovimientoKashId = traspaso.Id.Value;

        await _db.SaveChangesAsync(ct);
        await InvalidarTraspasosAsync(usuarioId);
        await _cacheService.RemoveAsync($"list_version:{(esGasto ? "Gasto" : "Ingreso")}:{usuarioId}");
        return Result.Success(traspaso.Id.Value);
    }

    private Traspaso CrearTraspaso(Cuenta origen, Cuenta destino, Cantidad importe, DateTime fecha, string? descripcion, Guid usuarioId)
    {
        var traspaso = Traspaso.Create(origen.Id, destino.Id, importe, FechaRegistro.CreateFromDatabase(fecha.Date),
            UsuarioId.CreateFromDatabase(usuarioId), string.IsNullOrWhiteSpace(descripcion) ? null : new Descripcion(descripcion));
        // El saldo se aplica a mano, lado a lado (el evento movería los dos sin mirar qué ya estaba incluido).
        traspaso.ClearDomainEvents();
        _db.Add(traspaso);
        return traspaso;
    }

    private static void Mover(Cuenta cuenta, decimal importe)
    {
        if (importe > 0) cuenta.Depositar(Cantidad.CreateFromDatabase(importe));
        else if (importe < 0) cuenta.Retirar(Cantidad.CreateFromDatabase(-importe));
    }

    private async Task<Dictionary<Guid, Cuenta>> CuentasDelUsuarioAsync(Guid usuarioId, Guid[] ids, CancellationToken ct)
    {
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var vo = ids.Select(CuentaId.CreateFromDatabase).ToList();
        return await _db.Set<Cuenta>().AsTracking().Where(c => vo.Contains(c.Id) && c.UsuarioId == usuario).ToDictionaryAsync(c => c.Id.Value, ct);
    }

    private async Task InvalidarTraspasosAsync(Guid usuarioId)
    {
        await _cacheService.RemoveAsync($"list_version:Traspaso:{usuarioId}");
        await _cacheService.RemoveAsync($"list_version:Cuenta:{usuarioId}");
    }

    public async Task<Result<IReadOnlyList<SugerenciaRegla>>> GetSugerenciasReglasAsync(Guid usuarioId, CancellationToken ct = default)
        => Result.Success<IReadOnlyList<SugerenciaRegla>>(await CalcularSugerenciasAsync(usuarioId, null, ct));

    /// <summary>
    /// Comercios que el usuario ha clasificado siempre igual (al menos <see cref="VecesParaRegla"/> veces, aceptados desde la
    /// bandeja o emparejados con lo que apuntó a mano) y que ninguna regla cubre todavía.
    /// </summary>
    private async Task<List<SugerenciaRegla>> CalcularSugerenciasAsync(Guid usuarioId, ISet<string>? soloPatrones, CancellationToken ct)
    {
        var filas = await _db.BancaMovimientos.AsNoTracking()
            .Where(m => m.UsuarioId == usuarioId && !m.Provisional && m.CategoriaNombre != null && m.ConceptoNombre != null
                && (m.Estado == BancaMovimientoRecord.EstadoAceptado || m.Estado == BancaMovimientoRecord.EstadoEmparejado))
            .Select(m => new { m.Descripcion, m.EsGasto, m.CategoriaNombre, m.ConceptoNombre })
            .ToListAsync(ct);
        var reglas = (await _reglas.GetActivasOrdenadasAsync(usuarioId, ct)).ToList();
        var sinClasificar = new ValoresPorDefecto().CategoriaGastoNombre;

        return filas
            .Select(f => (Patron: PatronBanco.Sugerido(f.Descripcion), Fila: f))
            .Where(x => x.Patron is not null && (soloPatrones is null || soloPatrones.Contains(x.Patron.ToLowerInvariant())))
            .GroupBy(x => (x.Patron!.ToLowerInvariant(), x.Fila.EsGasto))
            .Where(g => g.Count() >= VecesParaRegla)
            .Select(g =>
            {
                var clasificaciones = g.Select(x => (x.Fila.CategoriaNombre!.Trim().ToLowerInvariant(), x.Fila.ConceptoNombre!.Trim().ToLowerInvariant())).Distinct().Count();
                var primera = g.First();
                var tipo = primera.Fila.EsGasto ? "gasto" : "ingreso";
                if (clasificaciones != 1 || primera.Fila.CategoriaNombre!.Equals(sinClasificar, StringComparison.OrdinalIgnoreCase)
                    || CubiertaPorRegla(reglas, primera.Fila.Descripcion, tipo))
                    return null;
                return new SugerenciaRegla(primera.Patron!, tipo, primera.Fila.CategoriaNombre!.Trim(), primera.Fila.ConceptoNombre!.Trim(),
                    primera.Fila.EsGasto ? PatronBanco.Contraparte(primera.Fila.Descripcion) : null, g.Count(), primera.Fila.Descripcion);
            })
            .Where(s => s is not null).Select(s => s!)
            .OrderByDescending(s => s.Veces)
            .ToList();
    }

    /// <summary>Crea las reglas de los comercios recién aceptados que ya se han clasificado igual las veces suficientes.</summary>
    private async Task<List<string>> AprenderReglasAsync(Guid usuarioId, ISet<string> patrones, CancellationToken ct)
    {
        var creadas = new List<string>();
        if (patrones.Count == 0) return creadas;
        try
        {
            foreach (var s in await CalcularSugerenciasAsync(usuarioId, patrones, ct))
            {
                var r = await _sender.Send(new CreateReglaCategorizacionCommand
                {
                    Patron = s.Patron, Tipo = s.Tipo, CategoriaNombre = s.CategoriaNombre, ConceptoNombre = s.ConceptoNombre,
                    ProveedorNombre = s.ProveedorNombre, UsuarioId = usuarioId
                }, ct);
                if (r.IsSuccess) creadas.Add($"{s.Patron} → {s.CategoriaNombre}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Los movimientos ya están creados: si falla aprender la regla, se propondrá en "sugerencias".
            _logger.LogWarning(ex, "No se pudieron crear reglas automáticas para {UsuarioId}", usuarioId);
        }
        return creadas;
    }

    private static bool CubiertaPorRegla(IEnumerable<ReglaCategorizacionDto> reglas, string descripcion, string tipo)
        => reglas.Any(r => (string.IsNullOrEmpty(r.Tipo) || r.Tipo.Equals(tipo, StringComparison.OrdinalIgnoreCase))
            && r.Patron.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Any(p => descripcion.Contains(p, StringComparison.OrdinalIgnoreCase)));

    private static string? Recortar200(string? texto) => texto is null ? null : texto.Trim() is var t && t.Length > 200 ? t[..200] : texto.Trim();

    /// <summary>Concepto → (categoría, concepto) por nombre.</summary>
    private async Task<Dictionary<Guid, (string Categoria, string Concepto)>> ClasificacionConceptosAsync(List<Guid> conceptoIds, CancellationToken ct)
    {
        var ids = conceptoIds.Select(ConceptoId.CreateFromDatabase).ToList();
        var conceptos = await _db.Set<Concepto>().AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.Nombre, c.CategoriaId }).ToListAsync(ct);
        var categoriaIds = conceptos.Select(c => c.CategoriaId).Distinct().ToList();
        var categorias = await _db.Set<Categoria>().AsNoTracking().Where(c => categoriaIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Nombre }).ToDictionaryAsync(c => c.Id.Value, c => c.Nombre.Value, ct);
        return conceptos.Where(c => categorias.ContainsKey(c.CategoriaId.Value))
            .ToDictionary(c => c.Id.Value, c => (categorias[c.CategoriaId.Value], c.Nombre.Value));
    }

    /// <summary>Categorías del usuario: nombre en minúsculas → nombre tal cual.</summary>
    private async Task<Dictionary<string, string>> CategoriasUsuarioAsync(Guid usuarioId, CancellationToken ct)
    {
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var nombres = await _db.Set<Categoria>().AsNoTracking().Where(c => c.IdUsuario == usuario).Select(c => c.Nombre).ToListAsync(ct);
        return nombres.Select(n => n.Value).GroupBy(n => n.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>
    /// Crea los pendientes claros: los clasifica una regla, no son posibles duplicados, ni parte de un traspaso,
    /// ni provisionales, ni el usuario deshizo antes su aceptación automática. Devuelve cuántos se han creado.
    /// </summary>
    private async Task<int> AutoAceptarAsync(Guid usuarioId, CancellationToken ct)
    {
        await EmparejarPendientesAsync(usuarioId, ct);
        var bandeja = await GetPendientesAsync(usuarioId, ct);
        if (bandeja.IsFailure || bandeja.Value.Count == 0) return 0;

        var excluidos = (await _db.BancaMovimientos.AsNoTracking()
                .Where(m => m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoPendiente && (m.SinAuto || m.Provisional))
                .Select(m => m.Id).ToListAsync(ct))
            .ToHashSet();
        var claros = bandeja.Value
            .Where(p => p.ReglaAplicada && !p.EsDuplicado && !p.Provisional && p.TraspasoConId is null && p.TraspasoCuentaId is null
                // Podría ser un programado esperado: lo decide el usuario, nunca una regla.
                && p.ProgramadosCandidatos is not { Count: > 0 }
                && !excluidos.Contains(Guid.Parse(p.Id)))
            .Select(p => new MovimientoBancoConfirmar(Guid.Parse(p.Id), p.Fecha, p.Descripcion, p.Importe, p.Tipo, p.CuentaNombre,
                p.CategoriaNombre, p.ConceptoNombre, p.FormaPagoNombre, p.ProveedorNombre))
            .ToList();
        if (claros.Count == 0) return 0;

        var resultado = await ConfirmarPendientesAsync(usuarioId, claros, ct);
        var ids = claros.Select(c => c.Id).ToList();
        await _db.BancaMovimientos
            .Where(m => ids.Contains(m.Id) && m.Estado == BancaMovimientoRecord.EstadoAceptado)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.AceptadoAuto, true), ct);
        return resultado.Value.GastosCreados + resultado.Value.IngresosCreados;
    }

    public async Task<Result<IReadOnlyList<MovimientoBancoResumen>>> GetAutomaticosAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var desde = DateTime.UtcNow.AddDays(-DiasAutomaticosRecientes);
        var filas = await (
                from m in _db.BancaMovimientos
                join c in _db.BancaCuentas on m.CuentaBancoId equals c.Id
                where m.UsuarioId == usuarioId && m.Estado == BancaMovimientoRecord.EstadoAceptado && m.AceptadoAuto && m.FechaLectura >= desde
                orderby m.Fecha descending
                select new { m.Id, m.Fecha, m.Descripcion, m.Importe, m.EsGasto, c.CuentaKashId })
            .AsNoTracking().ToListAsync(ct);
        var nombres = await NombresCuentasKashAsync(usuarioId, ct);
        return Result.Success<IReadOnlyList<MovimientoBancoResumen>>(filas
            .Select(f => new MovimientoBancoResumen(f.Id, f.Fecha, f.Descripcion, f.Importe, f.EsGasto ? "gasto" : "ingreso",
                f.CuentaKashId is { } k && nombres.TryGetValue(k, out var n) ? n.Nombre : ""))
            .ToList());
    }

    public async Task<Result> DeshacerAutomaticoAsync(Guid usuarioId, Guid movimientoBancoId, CancellationToken ct = default)
    {
        var registro = await (
                from m in _db.BancaMovimientos.AsTracking()
                join c in _db.BancaCuentas on m.CuentaBancoId equals c.Id
                where m.Id == movimientoBancoId && m.UsuarioId == usuarioId
                    && m.Estado == BancaMovimientoRecord.EstadoAceptado && m.AceptadoAuto
                select new { Movimiento = m, c.CuentaKashId, c.SaldoFijadoEn })
            .FirstOrDefaultAsync(ct);
        if (registro is null) return Result.Failure(BancaErrors.NoEncontrado);
        var mov = registro.Movimiento;

        if (mov.MovimientoKashId is { } kashMovimientoId)
        {
            // Un programado de traspaso cumplido por el banco creó un traspaso, no un gasto o ingreso.
            var traspasoId = TraspasoId.CreateFromDatabase(kashMovimientoId);
            var esTraspaso = await _db.Set<Traspaso>().AnyAsync(t => t.Id == traspasoId, ct);
            var borrado = esTraspaso
                ? await _sender.Send(new DeleteTraspasoCommand(kashMovimientoId), ct)
                : mov.EsGasto
                    ? await _sender.Send(new DeleteGastoCommand(kashMovimientoId), ct)
                    : await _sender.Send(new DeleteIngresoCommand(kashMovimientoId), ct);
            if (esTraspaso && borrado.IsSuccess)
            {
                // El otro lado del traspaso, si se emparejó con él, vuelve a la bandeja.
                foreach (var otro in await _db.BancaMovimientos.AsTracking()
                             .Where(m => m.UsuarioId == usuarioId && m.Id != mov.Id && m.MovimientoKashId == kashMovimientoId
                                 && m.Estado == BancaMovimientoRecord.EstadoEmparejado).ToListAsync(ct))
                {
                    otro.Estado = BancaMovimientoRecord.EstadoPendiente;
                    otro.MovimientoKashId = null;
                }
                await InvalidarTraspasosAsync(usuarioId);
            }
            // Si el usuario ya lo había borrado, no hay nada que deshacer en Kash.
            if (borrado.IsFailure && borrado.Error.Type != ErrorType.NotFound) return Result.Failure(borrado.Error);

            if (borrado.IsSuccess) await CompensarBorradoAsync(mov, registro.CuentaKashId, registro.SaldoFijadoEn, ct);
        }

        mov.Estado = BancaMovimientoRecord.EstadoPendiente;
        mov.AceptadoAuto = false;
        mov.SinAuto = true;
        mov.MovimientoKashId = null;

        // Si cumplía un programado, la ocurrencia vuelve a esperarse (o queda vencida si su ventana ya pasó).
        foreach (var ocurrencia in await _db.ProgramadoOcurrencias.AsTracking()
                     .Where(o => o.BancaMovimientoId == mov.Id && o.Estado == ProgramadoOcurrenciaRecord.EstadoCumplida).ToListAsync(ct))
        {
            ocurrencia.Estado = ocurrencia.VentanaHasta.Date >= DateTime.Today
                ? ProgramadoOcurrenciaRecord.EstadoEsperada : ProgramadoOcurrenciaRecord.EstadoVencida;
            ocurrencia.MovimientoKashId = null;
            ocurrencia.BancaMovimientoId = null;
            ocurrencia.FechaActualizacion = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync(ct);
        await _cacheService.RemoveAsync($"list_version:Cuenta:{usuarioId}");
        return Result.Success();
    }

    /// <summary>
    /// Tras borrar lo que creó un movimiento del banco: si se creó sin mover el saldo (ya estaba en el del banco), el
    /// borrado lo ha revertido y hay que compensarlo. No guarda.
    /// ponytail: usa la fecha de saldo fijado actual; si se reajustó después, puede quedar una diferencia que
    /// "Usar el del banco" corrige.
    /// </summary>
    private async Task CompensarBorradoAsync(BancaMovimientoRecord mov, Guid? cuentaKashId, DateTime? saldoFijadoEn, CancellationToken ct)
    {
        if (cuentaKashId is not { } kashId || !(mov.Fecha.Date <= saldoFijadoEn?.Date)) return;
        var id = CuentaId.CreateFromDatabase(kashId);
        if (await _db.Set<Cuenta>().AsTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } cuenta)
            Mover(cuenta, mov.EsGasto ? -mov.Importe : mov.Importe);
    }

    public async Task<Result<IReadOnlyList<Guid>>> GetConfirmadosAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var ids = await _db.BancaMovimientos.AsNoTracking()
            .Where(m => m.UsuarioId == usuarioId && m.MovimientoKashId != null && !m.Provisional
                && (m.Estado == BancaMovimientoRecord.EstadoAceptado || m.Estado == BancaMovimientoRecord.EstadoEmparejado))
            .Select(m => m.MovimientoKashId!.Value).Distinct().ToListAsync(ct);
        return Result.Success<IReadOnlyList<Guid>>(ids);
    }

    /// <summary>
    /// Gastos e ingresos de cuentas vinculadas que, pasados 5 días, ningún movimiento del banco confirma y el usuario
    /// no ha dado por verificados. Solo se mira
    /// desde el primer movimiento leído de esa cuenta (antes no hay con qué comparar) y como mucho 60 días atrás.
    /// </summary>
    public async Task<Result<IReadOnlyList<MovimientoBancoResumen>>> GetSinConfirmarAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var cobertura = (await (
                    from m in _db.BancaMovimientos
                    join c in _db.BancaCuentas on m.CuentaBancoId equals c.Id
                    where m.UsuarioId == usuarioId && c.CuentaKashId != null
                    select new { KashId = c.CuentaKashId!.Value, m.Fecha })
                .AsNoTracking().ToListAsync(ct))
            .GroupBy(x => x.KashId)
            .ToDictionary(g => g.Key, g => g.Min(x => x.Fecha).Date);
        if (cobertura.Count == 0) return Result.Success<IReadOnlyList<MovimientoBancoResumen>>([]);

        var hasta = DateTime.Today.AddDays(-DiasSinConfirmar);
        var limite = DateTime.Today.AddDays(-DiasRevisionSinConfirmar);
        var usados = (await _db.BancaMovimientos.AsNoTracking()
                .Where(m => m.UsuarioId == usuarioId && m.MovimientoKashId != null)
                .Select(m => m.MovimientoKashId!.Value).ToListAsync(ct))
            .Concat(await _db.BancaVerificados.AsNoTracking().Where(v => v.UsuarioId == usuarioId).Select(v => v.MovimientoKashId).ToListAsync(ct))
            .ToHashSet();

        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var ids = cobertura.Keys.Select(CuentaId.CreateFromDatabase).ToList();
        // ponytail: fechas filtradas en memoria, como en el emparejado (FechaRegistro no se compara en SQL).
        var gastos = await _db.Set<Gasto>().AsNoTracking().Where(g => g.UsuarioId == usuario && ids.Contains(g.CuentaId))
            .Select(g => new { g.Id, g.CuentaId, g.Fecha, g.Importe, g.ConceptoId, g.Descripcion }).ToListAsync(ct);
        var ingresos = await _db.Set<Ingreso>().AsNoTracking().Where(i => i.UsuarioId == usuario && ids.Contains(i.CuentaId))
            .Select(i => new { i.Id, i.CuentaId, i.Fecha, i.Importe, i.ConceptoId, i.Descripcion }).ToListAsync(ct);

        var candidatos = gastos.Select(g => (Id: g.Id.Value, EsGasto: true, Cuenta: g.CuentaId.Value, Fecha: g.Fecha.Valor.Date, Importe: g.Importe.Valor, Concepto: g.ConceptoId, Texto: g.Descripcion?._Value))
            .Concat(ingresos.Select(i => (Id: i.Id.Value, EsGasto: false, Cuenta: i.CuentaId.Value, Fecha: i.Fecha.Valor.Date, Importe: i.Importe.Valor, Concepto: i.ConceptoId, Texto: i.Descripcion?._Value)))
            .Where(c => c.Fecha <= hasta && c.Fecha >= limite && c.Fecha >= cobertura[c.Cuenta] && !usados.Contains(c.Id))
            .OrderByDescending(c => c.Fecha)
            .ToList();

        var conceptoIds = candidatos.Select(c => c.Concepto).Distinct().ToList();
        var conceptos = await _db.Set<Concepto>().AsNoTracking().Where(c => conceptoIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Nombre }).ToDictionaryAsync(c => c.Id.Value, c => c.Nombre.Value, ct);
        var nombres = await NombresCuentasKashAsync(usuarioId, ct);
        return Result.Success<IReadOnlyList<MovimientoBancoResumen>>(candidatos
            .Select(c => new MovimientoBancoResumen(c.Id, c.Fecha,
                conceptos.GetValueOrDefault(c.Concepto.Value) ?? c.Texto ?? "", c.Importe, c.EsGasto ? "gasto" : "ingreso",
                nombres.TryGetValue(c.Cuenta, out var n) ? n.Nombre : ""))
            .ToList());
    }

    // ---------------------------------------------------------------- Resolver el aviso de sin confirmar

    public async Task<Result<IReadOnlyList<CandidatoBanco>>> GetCandidatosAsync(Guid usuarioId, string tipo, Guid movimientoId, CancellationToken ct = default)
    {
        if (await ApunteAsync(usuarioId, tipo, movimientoId, ct) is not { } apunte)
            return Result.Failure<IReadOnlyList<CandidatoBanco>>(BancaErrors.NoEncontrado);

        var candidatos = (await CandidatosDeAsync(usuarioId, apunte, ct))
            .OrderByDescending(c => c.Movimiento.Importe == apunte.Importe)
            .ThenBy(c => Math.Abs((c.Movimiento.Fecha.Date - apunte.Fecha).TotalDays))
            .Take(MaxCandidatos).ToList();

        var conceptos = await ClasificacionConceptosAsync(candidatos.Where(c => c.Duplicado is not null).Select(c => c.Duplicado!.ConceptoId).Distinct().ToList(), ct);
        var nombres = await NombresCuentasKashAsync(usuarioId, ct);
        return Result.Success<IReadOnlyList<CandidatoBanco>>(candidatos
            .Select(c => new CandidatoBanco(c.Movimiento.Id, c.Movimiento.Fecha, c.Movimiento.Descripcion, c.Movimiento.Importe,
                c.Duplicado is not { } d ? null : new MovimientoBancoResumen(d.Id, d.Fecha,
                    conceptos.TryGetValue(d.ConceptoId, out var cl) ? cl.Concepto : "", d.Importe, d.EsGasto ? "gasto" : "ingreso",
                    nombres.TryGetValue(d.CuentaId, out var n) ? n.Nombre : "")))
            .ToList());
    }

    public async Task<Result> EnlazarAsync(Guid usuarioId, string tipo, Guid movimientoId, Guid movimientoBancoId, string? conservar, CancellationToken ct = default)
    {
        if (await ApunteAsync(usuarioId, tipo, movimientoId, ct) is not { } apunte
            || !await _db.BancaMovimientos.AnyAsync(m => m.Id == movimientoBancoId && m.UsuarioId == usuarioId, ct))
            return Result.Failure(BancaErrors.NoEncontrado);
        if (await _db.BancaMovimientos.AnyAsync(m => m.UsuarioId == usuarioId && m.MovimientoKashId == movimientoId, ct))
            return Result.Failure(BancaErrors.YaConfirmado);
        if ((await CandidatosDeAsync(usuarioId, apunte, ct)).FirstOrDefault(c => c.Movimiento.Id == movimientoBancoId) is not { } candidato)
            return Result.Failure(BancaErrors.NoEsCandidato);

        var mov = candidato.Movimiento;
        if (candidato.Duplicado is { } existente)
        {
            if (conservar is not (ConservarDuplicado.Apuntado or ConservarDuplicado.Existente))
                return Result.Failure(BancaErrors.DuplicadoSinResolver);

            var (queda, sobra) = conservar == ConservarDuplicado.Apuntado ? (apunte, existente) : (existente, apunte);
            var borrado = sobra.EsGasto
                ? await _sender.Send(new DeleteGastoCommand(sobra.Id), ct)
                : await _sender.Send(new DeleteIngresoCommand(sobra.Id), ct);
            if (borrado.IsFailure) return Result.Failure(borrado.Error);

            // Solo lo creado al aceptarlo del banco pudo no mover el saldo, y solo si sigue en la cuenta vinculada.
            if (sobra == existente && mov.Estado == BancaMovimientoRecord.EstadoAceptado && sobra.CuentaId == apunte.CuentaId)
            {
                var fijadoEn = await _db.BancaCuentas.Where(c => c.Id == mov.CuentaBancoId).Select(c => c.SaldoFijadoEn).FirstOrDefaultAsync(ct);
                await CompensarBorradoAsync(mov, sobra.CuentaId, fijadoEn, ct);
            }
            foreach (var o in await _db.ProgramadoOcurrencias.AsTracking()
                         .Where(o => o.UsuarioId == usuarioId && o.MovimientoKashId == sobra.Id).ToListAsync(ct))
            {
                o.MovimientoKashId = queda.Id;
                o.FechaActualizacion = DateTime.UtcNow;
            }
        }

        if (candidato.Duplicado is null || conservar == ConservarDuplicado.Apuntado)
        {
            mov.Estado = BancaMovimientoRecord.EstadoEmparejado;
            mov.MovimientoKashId = apunte.Id;
            // Deja de ser un automático: deshacerlo borraría lo que el usuario apuntó a mano.
            mov.AceptadoAuto = false;
            if ((await ClasificacionConceptosAsync([apunte.ConceptoId], ct)).TryGetValue(apunte.ConceptoId, out var cl))
                (mov.CategoriaNombre, mov.ConceptoNombre) = cl;
        }

        await _db.SaveChangesAsync(ct);
        if (candidato.Duplicado is not null) await _cacheService.RemoveAsync($"list_version:Cuenta:{usuarioId}");
        return Result.Success();
    }

    public async Task<Result> VerificarAsync(Guid usuarioId, string tipo, Guid movimientoId, CancellationToken ct = default)
    {
        if (await ApunteAsync(usuarioId, tipo, movimientoId, ct) is null) return Result.Failure(BancaErrors.NoEncontrado);
        if (await _db.BancaVerificados.AnyAsync(v => v.MovimientoKashId == movimientoId, ct)) return Result.Success();

        _db.BancaVerificados.Add(new BancaVerificadoRecord { MovimientoKashId = movimientoId, UsuarioId = usuarioId, Fecha = DateTime.UtcNow });
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> QuitarVerificacionAsync(Guid usuarioId, Guid movimientoId, CancellationToken ct = default)
    {
        await _db.BancaVerificados.Where(v => v.MovimientoKashId == movimientoId && v.UsuarioId == usuarioId).ExecuteDeleteAsync(ct);
        return Result.Success();
    }

    /// <summary>Gasto o ingreso de Kash (no en la papelera).</summary>
    private sealed record Apunte(Guid Id, bool EsGasto, Guid CuentaId, DateTime Fecha, decimal Importe, Guid ConceptoId);

    /// <param name="Duplicado">Otro gasto o ingreso que sigue existiendo y ya está enlazado con el movimiento.</param>
    private sealed record CandidatoEnlace(BancaMovimientoRecord Movimiento, Apunte? Duplicado);

    private async Task<Apunte?> ApunteAsync(Guid usuarioId, string tipo, Guid id, CancellationToken ct)
        => tipo?.ToLowerInvariant() is "gasto" or "ingreso"
            ? (await ApuntesAsync(usuarioId, tipo.Equals("gasto", StringComparison.OrdinalIgnoreCase), [id], ct)).GetValueOrDefault(id)
            : null;

    private async Task<Dictionary<Guid, Apunte>> ApuntesAsync(Guid usuarioId, bool esGasto, List<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        if (esGasto)
        {
            var gastoIds = ids.Select(GastoId.CreateFromDatabase).ToList();
            return (await _db.Set<Gasto>().AsNoTracking().Where(g => g.UsuarioId == usuario && gastoIds.Contains(g.Id))
                    .Select(g => new { g.Id, g.CuentaId, g.Fecha, g.Importe, g.ConceptoId }).ToListAsync(ct))
                .ToDictionary(g => g.Id.Value, g => new Apunte(g.Id.Value, true, g.CuentaId.Value, g.Fecha.Valor.Date, g.Importe.Valor, g.ConceptoId.Value));
        }
        var ingresoIds = ids.Select(IngresoId.CreateFromDatabase).ToList();
        return (await _db.Set<Ingreso>().AsNoTracking().Where(i => i.UsuarioId == usuario && ingresoIds.Contains(i.Id))
                .Select(i => new { i.Id, i.CuentaId, i.Fecha, i.Importe, i.ConceptoId }).ToListAsync(ct))
            .ToDictionary(i => i.Id.Value, i => new Apunte(i.Id.Value, false, i.CuentaId.Value, i.Fecha.Valor.Date, i.Importe.Valor, i.ConceptoId.Value));
    }

    /// <summary>
    /// Movimientos leídos (en cualquier estado) de la misma cuenta y tipo, con fecha e importe parecidos. Es el mismo
    /// filtro para enseñarlos y para enlazar. Sin los provisionales (pueden desaparecer) ni los que son un traspaso.
    /// </summary>
    private async Task<List<CandidatoEnlace>> CandidatosDeAsync(Guid usuarioId, Apunte apunte, CancellationToken ct)
    {
        var desde = apunte.Fecha.AddDays(-DiasCandidato);
        var hasta = apunte.Fecha.AddDays(DiasCandidato + 1);
        var margen = apunte.Importe * MargenImporteCandidato;
        var movimientos = (await _db.BancaMovimientos.AsTracking()
                .Where(m => m.UsuarioId == usuarioId && m.EsGasto == apunte.EsGasto && !m.Provisional && m.Fecha >= desde && m.Fecha < hasta
                    && _db.BancaCuentas.Any(c => c.Id == m.CuentaBancoId && c.CuentaKashId == apunte.CuentaId))
                .ToListAsync(ct))
            .Where(m => Math.Abs(m.Importe - apunte.Importe) <= margen).ToList();

        var enlazados = movimientos.Where(m => m.MovimientoKashId is not null).Select(m => m.MovimientoKashId!.Value).Distinct().ToList();
        // El enlace no se borra con el gasto o ingreso: solo hay duplicado si sigue existiendo.
        var duplicados = await ApuntesAsync(usuarioId, apunte.EsGasto, enlazados, ct);
        var traspasoIds = enlazados.Select(TraspasoId.CreateFromDatabase).ToList();
        var traspasos = traspasoIds.Count == 0 ? []
            : (await _db.Set<Traspaso>().AsNoTracking().Where(t => traspasoIds.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct)).Select(t => t.Value).ToHashSet();

        return movimientos
            .Where(m => m.MovimientoKashId is not { } id || !traspasos.Contains(id))
            .Select(m => new CandidatoEnlace(m, m.MovimientoKashId is { } id ? duplicados.GetValueOrDefault(id) : null))
            .ToList();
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
                        kash.Nombre is null ? null : x.CuentaKashId, kash.Nombre, kash.Nombre is null ? null : kash.Saldo,
                        x.SaldoFijadoEn is not null);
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
