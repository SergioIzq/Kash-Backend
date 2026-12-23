using Kash.Domain.Errors;
using System.Security.Cryptography;
using Hangfire;
using Kash.Application.Features.Banca;
using Kash.Application.Features.Programados;
using Kash.Application.Features.Movimientos.Commands.Preview;
using Kash.Application.Interfaces;
using Kash.Application.Interfaces.Repositories;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using Kash.Infrastructure.Services;
using Kash.Shared.Application.Dtos;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Services;
using SergioIzq.Infrastructure.Kernel.DependencyInjection;
using SergioIzq.Infrastructure.Kernel.Persistence;
using SergioIzq.Infrastructure.Kernel.Persistence.Interceptors;
using Xunit;

namespace Kash.Tests;

/// <summary>Conexión bancaria con Enable Banking simulado, sobre SQLite.</summary>
public sealed class BancaTests : IAsyncLifetime
{
    private static readonly Guid Usuario = Guid.NewGuid();
    private static readonly Guid Otro = Guid.NewGuid();
    private static readonly string ClavePem = RSA.Create(2048).ExportRSAPrivateKeyPem();

    private readonly SqliteConnection _conexion = new("Data Source=:memory:;Foreign Keys=False");
    private readonly EnableBankingFalso _banco = new();
    private readonly CreadorFalso _creador = new();
    private readonly BackgroundJobFalso _backgroundJobs = new();
    private readonly ReglasFalsas _reglas = new();
    private readonly PushFalso _push = new();
    private readonly IEmailService _emails = SaldoYProgramadosTests.Falso<IEmailService>.Con(_ => null);
    /// <summary>Como en producción: crear o borrar un movimiento mueve el saldo de su cuenta.</summary>
    private bool _despacharEventos;
    private ServiceProvider _sp = null!;

    public async Task InitializeAsync()
    {
        await _conexion.OpenAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Kash:Frontend:BaseUrl"] = "https://kash.test/" }).Build());
        // Igual que en producción (DependencyInjection): NoTracking por defecto fuera de Development.
        services.AddDbContext<KashDbContext>((sp, o) =>
        {
            o.UseSqlite(_conexion).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
            if (_despacharEventos) o.AddInterceptors(sp.GetRequiredService<DomainEventDispatcherInterceptor>());
        });
        // Antes que los dobles: el escaneo de repositorios registra los reales y estos lo sustituyen.
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<KashDbContext>());
        services.AddKernelUnitOfWork();
        services.AddKernelRepositories(typeof(BancaService).Assembly);
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddSingleton<IEnableBankingClient>(_banco);
        services.AddSingleton<IBackgroundJobClient>(_backgroundJobs);
        services.AddSingleton<IMovimientoBulkCreator>(_creador);
        services.AddSingleton<IMovimientoDuplicadoChecker, SinDuplicados>();
        services.AddSingleton<IReglaCategorizacionReadRepository>(_reglas);
        services.AddSingleton<IPushService>(_push);
        services.AddSingleton<IEmailService>(_emails);
        // Los manejadores de eventos arrastran repositorios de lectura (Dapper), que aquí no se llegan a usar.
        services.AddSingleton(SaldoYProgramadosTests.Falso<IDbConnectionFactory>.Con(_ => null));
        services.AddScoped<IOcurrenciasProgramadoService, OcurrenciasProgramadoService>();
        services.AddScoped<IClasificadorMovimientos, ClasificadorMovimientosService>();
        services.AddScoped<PropuestaMovimientos>();
        services.AddScoped<IUserContext>(_ => new UsuarioFijo(Usuario));
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(typeof(PropuestaMovimientos).Assembly, typeof(BancaService).Assembly));
        services.AddDistributedMemoryCache();
        services.AddKernelCache();
        services.AddScoped<BancaService>();
        _sp = services.BuildServiceProvider();

        await using var scope = _sp.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<KashDbContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _sp.DisposeAsync();
        await _conexion.DisposeAsync();
    }

    // ---------- Credenciales ----------

    [Fact]
    public async Task Guardar_credenciales_validas_las_cifra_y_nunca_devuelve_la_clave()
    {
        var r = await Banca(s => s.GuardarConfiguracionAsync(Usuario, "app-123", ClavePem));

        Assert.True(r.IsSuccess);
        Assert.Equal(new ConfiguracionBanca(true, "app-123", "Mi Kash", "https://kash.test/cuentas/banco/retorno"), r.Value);
        await using var scope = _sp.CreateAsyncScope();
        var guardada = await scope.ServiceProvider.GetRequiredService<KashDbContext>().BancaConfiguraciones.SingleAsync();
        Assert.DoesNotContain("PRIVATE KEY", guardada.ClavePrivadaCifrada);
        Assert.Equal("app-123", _banco.UltimoKid);
    }

    [Theory]
    [InlineData("no es una clave", false)]
    [InlineData(null, true)] // clave válida pero Enable Banking la rechaza
    public async Task Credenciales_invalidas_dan_400(string? pem, bool rechazaEnableBanking)
    {
        _banco.RechazarAplicacion = rechazaEnableBanking;

        var r = await Banca(s => s.GuardarConfiguracionAsync(Usuario, "app-123", pem ?? ClavePem));

        Assert.Equal("Banca.CredencialesNoValidas", r.Error.Code);
        await using var scope = _sp.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<KashDbContext>().BancaConfiguraciones.AnyAsync());
    }

    // ---------- Conexión ----------

    [Fact]
    public async Task Conectar_envia_state_y_la_url_de_retorno()
    {
        await Configurar(Usuario);

        var r = await Banca(s => s.IniciarConexionAsync(Usuario, "mock aspsp", "es"));

        Assert.Equal("https://banco.test/autorizar", r.Value.UrlAutorizacion);
        Assert.Equal(("Mock ASPSP", "ES", "https://kash.test/cuentas/banco/retorno"), (_banco.Auth!.Banco, _banco.Auth.Pais, _banco.Auth.UrlRetorno));
        Assert.Matches("^[0-9A-F]{48}$", _banco.Auth.State);
        Assert.InRange(_banco.Auth.ValidaHasta, DateTimeOffset.UtcNow.AddDays(179), DateTimeOffset.UtcNow.AddDays(180)); // el máximo del banco
    }

    [Fact]
    public async Task Completar_con_el_state_de_otro_usuario_da_400()
    {
        await Configurar(Usuario);
        await Configurar(Otro);
        await Banca(s => s.IniciarConexionAsync(Otro, "Mock ASPSP", "ES"));

        var r = await Banca(s => s.CompletarConexionAsync(Usuario, "code", _banco.Auth!.State));

        Assert.Equal("Banca.EstadoNoValido", r.Error.Code);
    }

    // ---------- Sincronización y bandeja ----------

    [Fact]
    public async Task Sincronizacion_manual_se_encola_una_vez_y_se_consulta_hasta_completar()
    {
        var (conexionId, _) = await ConectarYVincular();
        await using (var scope = _sp.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
            await db.BancaConexiones.Where(c => c.Id == conexionId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.UltimaSincronizacion, (DateTime?)null));
        }

        var trabajosAntes = _backgroundJobs.Creados;
        var encolada = await Banca(s => s.SincronizarAsync(Usuario, conexionId));
        Assert.True(encolada.IsSuccess);
        Assert.Equal("pendiente", encolada.Value.Estado);
        Assert.Equal(trabajosAntes + 1, _backgroundJobs.Creados);

        var repetida = await Banca(s => s.SincronizarAsync(Usuario, conexionId));
        Assert.True(repetida.IsSuccess);
        Assert.Equal("pendiente", repetida.Value.Estado);
        Assert.Equal(trabajosAntes + 1, _backgroundJobs.Creados);

        await Banca(s => s.EjecutarSincronizacionEnSegundoPlanoAsync(Usuario, conexionId));
        var finalizada = await Banca(s => s.GetSincronizacionAsync(Usuario, conexionId));
        Assert.True(finalizada.IsSuccess);
        Assert.Equal("completada", finalizada.Value.Estado);
        Assert.Equal(0, finalizada.Value.Nuevos);
        Assert.NotNull(finalizada.Value.FinalizadaEn);
    }

    [Fact]
    public async Task Estado_en_curso_antiguo_se_marca_fallido_al_consultarlo()
    {
        var (conexionId, _) = await ConectarYVincular();
        await using (var scope = _sp.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
            await db.BancaConexiones.Where(c => c.Id == conexionId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.EstadoSincronizacion, BancaConexionRecord.EstadoSincronizacionEnCurso)
                    .SetProperty(c => c.SincronizacionIniciadaEn, DateTime.UtcNow.AddMinutes(-6)));
        }

        var estado = await Banca(s => s.GetSincronizacionAsync(Usuario, conexionId));

        Assert.True(estado.IsSuccess);
        Assert.Equal("fallida", estado.Value.Estado);
        Assert.Contains("superó el tiempo máximo o se interrumpió", estado.Value.Error);
        Assert.NotNull(estado.Value.FinalizadaEn);
    }

    [Fact]
    public async Task Fallo_al_encolar_queda_visible_en_el_estado_de_sincronizacion()
    {
        var (conexionId, _) = await ConectarYVincular();
        await using (var scope = _sp.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
            await db.BancaConexiones.Where(c => c.Id == conexionId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.UltimaSincronizacion, (DateTime?)null));
        }

        _backgroundJobs.FallarCreacion = true;
        var resultado = await Banca(s => s.SincronizarAsync(Usuario, conexionId));
        var estado = await Banca(s => s.GetSincronizacionAsync(Usuario, conexionId));

        Assert.Equal("Banca.SincronizacionNoDisponible", resultado.Error.Code);
        Assert.Equal("fallida", estado.Value.Estado);
        Assert.Equal("No se pudo poner la sincronización en cola.", estado.Value.Error);
    }

    [Fact]
    public async Task Sincronizar_dos_veces_no_duplica_pendientes()
    {
        await ConectarYVincular();

        await Banca(s => s.SincronizarTodasAsync());
        await Banca(s => s.SincronizarTodasAsync());

        var pendientes = (await Banca(s => s.GetPendientesAsync(Usuario))).Value;
        Assert.Equal(2, pendientes.Count);
        Assert.Equal(["COMPRA MERCADONA", "NOMINA EMPRESA"], pendientes.Select(p => p.Descripcion));
        Assert.Equal(("gasto", 23.45m, "Mi cuenta", "Mock ASPSP"), (pendientes[0].Tipo, pendientes[0].Importe, pendientes[0].CuentaNombre, pendientes[0].Banco));
    }

    [Fact]
    public async Task Una_lectura_con_novedades_avisa_por_push_de_lo_pendiente_y_sin_novedades_no()
    {
        await ConectarYVincular();

        await Banca(s => s.SincronizarTodasAsync());
        var aviso = Assert.Single(_push.Enviadas);
        Assert.Equal(Usuario, aviso.UsuarioId);
        Assert.Equal("2 movimientos del banco por revisar", aviso.Notificacion.Titulo);
        Assert.Equal("/movimientos/banco", aviso.Notificacion.Url);
        Assert.Equal(TipoAvisoPush.Banco, aviso.Notificacion.Tipo);

        // Forzar otra lectura: el banco devuelve lo mismo, no hay nada nuevo y no se vuelve a avisar.
        await using (var scope = _sp.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<KashDbContext>().BancaConexiones
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.UltimaSincronizacion, DateTime.UtcNow.AddDays(-1)));
        }
        await Banca(s => s.SincronizarTodasAsync());
        Assert.Single(_push.Enviadas);
    }

    [Fact]
    public async Task Un_pendiente_descartado_no_reaparece()
    {
        await ConectarYVincular();
        var pendientes = (await Banca(s => s.GetPendientesAsync(Usuario))).Value;

        Assert.Equal(1, (await Banca(s => s.DescartarPendientesAsync(Usuario, [Guid.Parse(pendientes[0].Id)]))).Value);
        await Banca(s => s.SincronizarTodasAsync());

        Assert.Equal(["NOMINA EMPRESA"], (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Select(p => p.Descripcion));
    }

    [Fact]
    public async Task Confirmar_crea_los_movimientos_y_los_saca_de_la_bandeja()
    {
        await ConectarYVincular();
        var pendientes = (await Banca(s => s.GetPendientesAsync(Usuario))).Value;

        var r = await Banca(s => s.ConfirmarPendientesAsync(Usuario, pendientes.Select(Confirmar).ToList()));

        Assert.Equal((1, 1, 0), (r.Value.GastosCreados, r.Value.IngresosCreados, r.Value.Fallidos));
        Assert.Equal(["COMPRA MERCADONA", "NOMINA EMPRESA"], _creador.Creados.Select(c => c.Descripcion));
        Assert.Empty((await Banca(s => s.GetPendientesAsync(Usuario))).Value);
        await Banca(s => s.SincronizarTodasAsync());
        Assert.Empty((await Banca(s => s.GetPendientesAsync(Usuario))).Value); // aceptados: tampoco vuelven
    }

    // ---------- Saldo ----------

    [Fact]
    public async Task La_primera_lectura_tras_vincular_pone_el_saldo_de_Kash_igual_al_del_banco()
    {
        await ConectarYVincular(); // la cuenta de Kash se creó con 1500

        var cuenta = (await Banca(s => s.GetConexionesAsync(Usuario))).Value.Single().Cuentas[0];

        Assert.Equal((1523.40m, 1523.40m), (cuenta.SaldoBanco, cuenta.SaldoKash));
    }

    [Fact]
    public async Task Solo_mueven_el_saldo_los_pendientes_posteriores_al_saldo_fijado()
    {
        var (_, cuentaBancoId) = await ConectarYVincular();
        await FijarSaldoEn(cuentaBancoId, DateTime.Today.AddDays(-1)); // nómina (ayer) dentro; Mercadona (hoy) fuera
        var pendientes = (await Banca(s => s.GetPendientesAsync(Usuario))).Value;

        await Banca(s => s.ConfirmarPendientesAsync(Usuario, pendientes.Select(Confirmar).ToList()));

        Assert.Equal(["COMPRA MERCADONA", "NOMINA EMPRESA"], _creador.Creados.Select(c => c.Descripcion));
        Assert.Equal([true, false], _creador.AplicarSaldo);
    }

    [Fact]
    public async Task Un_pendiente_llevado_a_otra_cuenta_mueve_su_saldo_aunque_sea_antiguo()
    {
        await ConectarYVincular();
        await CrearCuentaKash(Usuario, "Otra");
        var nomina = (await Banca(s => s.GetPendientesAsync(Usuario))).Value[1];

        await Banca(s => s.ConfirmarPendientesAsync(Usuario, [Confirmar(nomina) with { CuentaNombre = "Otra" }]));

        Assert.Equal([true], _creador.AplicarSaldo);
    }

    [Fact]
    public async Task Ajustar_saldo_pone_el_de_Kash_igual_al_ultimo_del_banco()
    {
        var (_, cuentaBancoId) = await ConectarYVincular();
        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<KashDbContext>().BancaCuentas.Where(c => c.Id == cuentaBancoId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.SaldoBanco, -12.5m)); // descubierto

        Assert.True((await Banca(s => s.AjustarSaldoAsync(Usuario, cuentaBancoId))).IsSuccess);

        Assert.Equal(-12.5m, (await Banca(s => s.GetConexionesAsync(Usuario))).Value.Single().Cuentas[0].SaldoKash);
        Assert.Equal("General.NotFound", (await Banca(s => s.AjustarSaldoAsync(Otro, cuentaBancoId))).Error.Code);
        await Banca(s => s.VincularCuentaAsync(Usuario, cuentaBancoId, null));
        Assert.Equal("Banca.SinSaldoBanco", (await Banca(s => s.AjustarSaldoAsync(Usuario, cuentaBancoId))).Error.Code);
    }

    // ---------- Usuarios que ya llevaban sus cuentas ----------

    [Fact]
    public async Task Lo_que_ya_estaba_apuntado_a_mano_se_empareja_y_no_vuelve_a_la_bandeja()
    {
        await ConectarYVincular();
        var cuenta = await CuentaKashVinculada();
        await CrearGastoKash(cuenta, 23.45m, DateTime.Today.AddDays(-2)); // "Mercadona" apuntado a mano, otra fecha y texto

        var emparejados = (await Banca(s => s.EmparejarPendientesAsync(Usuario))).Value;

        Assert.Equal(["COMPRA MERCADONA"], emparejados.Select(e => e.Descripcion));
        Assert.Equal(["NOMINA EMPRESA"], (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Select(p => p.Descripcion));
        Assert.Empty((await Banca(s => s.EmparejarPendientesAsync(Usuario))).Value); // el gasto ya está usado
    }

    [Fact]
    public async Task Un_traspaso_apuntado_a_mano_empareja_la_salida_del_banco()
    {
        await ConectarYVincular();
        var cuenta = await CuentaKashVinculada();
        var ahorro = await CrearCuentaKash(Usuario, "Ahorro");
        await using (var scope = _sp.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
            db.Add(Traspaso.Create(CuentaId.CreateFromDatabase(cuenta), CuentaId.CreateFromDatabase(ahorro), Cantidad.CreateFromDatabase(23.45m),
                FechaRegistro.CreateFromDatabase(DateTime.Today), UsuarioId.CreateFromDatabase(Usuario), null));
            await db.SaveChangesAsync();
        }

        var emparejados = (await Banca(s => s.EmparejarPendientesAsync(Usuario))).Value;

        Assert.Equal(["COMPRA MERCADONA"], emparejados.Select(e => e.Descripcion));
    }

    [Fact]
    public async Task Vincular_una_cuenta_con_historial_no_pisa_su_saldo_e_importa_solo_desde_hoy()
    {
        await ConectarYVincular(prepararCuenta: id => CrearGastoKash(id, 10m, DateTime.Today.AddDays(-30)));

        var cuenta = (await Banca(s => s.GetConexionesAsync(Usuario))).Value.Single().Cuentas[0];

        Assert.False(cuenta.SaldoFijado);
        Assert.NotEqual(1523.40m, cuenta.SaldoKash);
        // La nómina es de ayer: anterior a "importar desde" (hoy), no entra.
        Assert.Equal(["COMPRA MERCADONA"], (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Select(p => p.Descripcion));
    }

    // ---------- Aceptación automática ----------

    [Fact]
    public async Task Con_auto_aceptar_lo_que_encaja_con_una_regla_se_crea_solo_y_se_puede_deshacer()
    {
        _reglas.Reglas.Add(new ReglaCategorizacionDto { Id = Guid.NewGuid(), Patron = "mercadona", Tipo = "gasto", CategoriaNombre = "Alimentación", Activo = true });
        var (conexionId, _) = await ConectarYVincular(prepararCuenta: async _ => Assert.True((await Banca(s => s.SetAutoAceptarAsync(Usuario, true))).IsSuccess));

        Assert.Equal(["COMPRA MERCADONA"], _creador.Creados.Select(c => c.Descripcion));
        Assert.Equal(["NOMINA EMPRESA"], (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Select(p => p.Descripcion));
        var automatico = (await Banca(s => s.GetAutomaticosAsync(Usuario))).Value.Single();
        Assert.Equal(("COMPRA MERCADONA", "gasto", "Mi cuenta"), (automatico.Descripcion, automatico.Tipo, automatico.CuentaNombre));
        Assert.True((await Banca(s => s.GetConfiguracionAsync(Usuario))).Value.AutoAceptar);

        Assert.True((await Banca(s => s.DeshacerAutomaticoAsync(Usuario, automatico.Id))).IsSuccess);
        await PermitirSincronizarYa(conexionId);
        await Banca(s => s.SincronizarTodasAsync());

        // Vuelve a la bandeja y ya no se acepta solo.
        Assert.Single(_creador.Creados);
        Assert.Empty((await Banca(s => s.GetAutomaticosAsync(Usuario))).Value);
        Assert.Contains("COMPRA MERCADONA", (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Select(p => p.Descripcion));
    }

    [Fact]
    public async Task Sin_auto_aceptar_nada_se_crea_solo()
    {
        _reglas.Reglas.Add(new ReglaCategorizacionDto { Id = Guid.NewGuid(), Patron = "mercadona", Tipo = "gasto", CategoriaNombre = "Alimentación", Activo = true });

        await ConectarYVincular();

        Assert.Empty(_creador.Creados);
        Assert.Equal(2, (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Count);
    }

    // ---------- Programados esperados ----------

    [Fact]
    public async Task Un_programado_que_encaja_seguro_se_cumple_con_el_banco_sin_auto_aceptar()
    {
        Guid programado = default;
        await ConectarYVincular(prepararCuenta: async cuenta => programado = await CrearGastoProgramado(cuenta, 23.45m, DateTime.Today));

        var creado = Assert.Single(_creador.Creados);
        Assert.Equal((23.45m, DateTime.Today, "Supermercado", "Comida", "Mi cuenta", "Tarjeta"),
            (creado.Importe, creado.Fecha, creado.ConceptoNombre, creado.CategoriaNombre, creado.CuentaNombre, creado.FormaPagoNombre));
        Assert.Equal(["NOMINA EMPRESA"], (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Select(p => p.Descripcion));
        Assert.Equal("COMPRA MERCADONA", Assert.Single((await Banca(s => s.GetAutomaticosAsync(Usuario))).Value).Descripcion);
        Assert.Contains(_push.Enviadas, e => e.Notificacion.Titulo == "Recibo recibido");

        var (ocurrencia, huella) = await OcurrenciaYHuella(programado);
        Assert.Equal((ProgramadoOcurrenciaRecord.EstadoCumplida, "COMPRA MERCADONA"), (ocurrencia!.Estado, huella));

        // El programado ya no crea nada al ejecutarse ese día.
        var cuenta = await CuentaKashVinculada();
        var decision = await Ocurrencias(s => s.DecidirEjecucionAsync(TipoProgramado.Gasto, programado, Usuario, "Mensual", DateTime.Today, [cuenta], null));
        Assert.Equal(DecisionEjecucion.Hecha, decision.Decision);
    }

    [Fact]
    public async Task Dos_programados_iguales_se_preguntan_y_al_confirmar_se_aprende_la_huella()
    {
        Guid netflix = default, spotify = default;
        await ConectarYVincular(prepararCuenta: async cuenta =>
        {
            netflix = await CrearGastoProgramado(cuenta, 23.45m, DateTime.Today, "Netflix");
            spotify = await CrearGastoProgramado(cuenta, 23.45m, DateTime.Today.AddDays(1), "Spotify");
        });

        Assert.Empty(_creador.Creados);
        var pendiente = (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion == "COMPRA MERCADONA");
        Assert.Equal(new[] { netflix, spotify }.Order(), pendiente.ProgramadosCandidatos!.Select(c => c.ProgramadoId).Order());

        var candidato = pendiente.ProgramadosCandidatos!.Single(c => c.ProgramadoId == spotify);
        Assert.True((await Banca(s => s.ConfirmarProgramadoAsync(Usuario, Guid.Parse(pendiente.Id), TipoProgramado.Gasto, spotify, candidato.FechaPrevista))).IsSuccess);

        Assert.Equal("Spotify", Assert.Single(_creador.Creados).ConceptoNombre);
        Assert.Equal("COMPRA MERCADONA", (await OcurrenciaYHuella(spotify)).Huella);
        Assert.Null((await OcurrenciaYHuella(netflix)).Huella);
        // Ya no se puede confirmar otra vez.
        Assert.True((await Banca(s => s.ConfirmarProgramadoAsync(Usuario, Guid.Parse(pendiente.Id), TipoProgramado.Gasto, spotify, candidato.FechaPrevista))).IsFailure);
    }

    [Fact]
    public async Task Con_un_programado_candidato_la_regla_no_lo_acepta_sola_y_rechazarlo_lo_devuelve_al_flujo_normal()
    {
        _reglas.Reglas.Add(new ReglaCategorizacionDto { Id = Guid.NewGuid(), Patron = "mercadona", Tipo = "gasto", CategoriaNombre = "Alimentación", Activo = true });
        await ConectarYVincular(prepararCuenta: async cuenta =>
        {
            Assert.True((await Banca(s => s.SetAutoAceptarAsync(Usuario, true))).IsSuccess);
            await CrearGastoProgramado(cuenta, 25m, DateTime.Today, margen: 20); // importe variable sin huella: dudoso
        });

        Assert.Empty(_creador.Creados);
        var pendiente = (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion == "COMPRA MERCADONA");
        Assert.Single(pendiente.ProgramadosCandidatos!);

        Assert.True((await Banca(s => s.RechazarProgramadoAsync(Usuario, Guid.Parse(pendiente.Id)))).IsSuccess);
        Assert.Null((await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion == "COMPRA MERCADONA").ProgramadosCandidatos);
    }

    [Fact]
    public async Task Una_ocurrencia_pasada_sin_registrar_no_se_cumple_porque_ya_la_creo_el_programado()
    {
        await ConectarYVincular(prepararCuenta: async cuenta => await CrearGastoProgramado(cuenta, 23.45m, DateTime.Today.AddDays(-2)));

        Assert.Empty(_creador.Creados);
        Assert.Null((await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion == "COMPRA MERCADONA").ProgramadosCandidatos);
    }

    [Fact]
    public async Task Deshacer_un_encaje_vuelve_a_esperar_la_ocurrencia_y_deja_la_sugerencia()
    {
        Guid programado = default;
        await ConectarYVincular(prepararCuenta: async cuenta => programado = await CrearGastoProgramado(cuenta, 23.45m, DateTime.Today));
        var automatico = Assert.Single((await Banca(s => s.GetAutomaticosAsync(Usuario))).Value);

        Assert.True((await Banca(s => s.DeshacerAutomaticoAsync(Usuario, automatico.Id))).IsSuccess);

        Assert.Equal(ProgramadoOcurrenciaRecord.EstadoEsperada, (await OcurrenciaYHuella(programado)).Ocurrencia!.Estado);
        var pendiente = (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion == "COMPRA MERCADONA");
        Assert.Equal(programado, Assert.Single(pendiente.ProgramadosCandidatos!).ProgramadoId);
        Assert.Empty((await Banca(s => s.EmparejarPendientesAsync(Usuario))).Value); // deshecho: ya no se cumple solo
    }

    [Fact]
    public async Task Al_ejecutar_espera_con_conexion_sana_y_crea_con_la_conexion_caducada()
    {
        var (conexionId, _) = await ConectarYVincular();
        var cuenta = await CuentaKashVinculada();
        var programado = Guid.NewGuid();

        var espera = await Ocurrencias(s => s.DecidirEjecucionAsync(TipoProgramado.Gasto, programado, Usuario, "Mensual", DateTime.Today.AddDays(5), [cuenta], null));
        Assert.Equal((DecisionEjecucion.Esperar, DateTime.Today.AddDays(5)), (espera.Decision, espera.FechaPrevista));
        Assert.Equal(DecisionEjecucion.Esperar, (await Ocurrencias(s => s.DecidirEjecucionAsync(TipoProgramado.Gasto, programado, Usuario, "Mensual", DateTime.Today.AddDays(5), [cuenta], null))).Decision);

        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<KashDbContext>().BancaConexiones.Where(c => c.Id == conexionId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Caducada, true));
        var crea = await Ocurrencias(s => s.DecidirEjecucionAsync(TipoProgramado.Gasto, Guid.NewGuid(), Usuario, "Mensual", DateTime.Today, [cuenta], null));
        Assert.Equal((DecisionEjecucion.Crear, true), (crea.Decision, crea.CuentaVinculada));

        var sinBanco = await Ocurrencias(s => s.DecidirEjecucionAsync(TipoProgramado.Gasto, Guid.NewGuid(), Usuario, "Mensual", DateTime.Today, [Guid.NewGuid()], null));
        Assert.Equal((DecisionEjecucion.Crear, false), (sinBanco.Decision, sinBanco.CuentaVinculada));
    }

    [Fact]
    public async Task Una_esperada_que_no_llega_vence_y_avisa_sin_crear_nada()
    {
        Guid programado = default;
        await ConectarYVincular(prepararCuenta: async cuenta => programado = await CrearGastoProgramado(cuenta, 99m, DateTime.Today.AddDays(-10)));
        var cuenta = await CuentaKashVinculada();
        Assert.Equal(DecisionEjecucion.Esperar, (await Ocurrencias(s =>
            s.DecidirEjecucionAsync(TipoProgramado.Gasto, programado, Usuario, "Mensual", DateTime.Today.AddDays(-10), [cuenta], DateTime.Today.AddDays(-10)))).Decision);

        await Ocurrencias(s => s.ProcesarVencidasAsync());

        Assert.Equal(ProgramadoOcurrenciaRecord.EstadoVencida, (await OcurrenciaYHuella(programado)).Ocurrencia!.Estado);
        Assert.Contains(_push.Enviadas, e => e.Notificacion.Titulo == "Recibo vencido");
        Assert.Empty(_creador.Creados);
    }

    private async Task<T> Ocurrencias<T>(Func<IOcurrenciasProgramadoService, Task<T>> accion)
    {
        await using var scope = _sp.CreateAsyncScope();
        return await accion(scope.ServiceProvider.GetRequiredService<IOcurrenciasProgramadoService>());
    }

    private async Task Ocurrencias(Func<IOcurrenciasProgramadoService, Task> accion)
    {
        await using var scope = _sp.CreateAsyncScope();
        await accion(scope.ServiceProvider.GetRequiredService<IOcurrenciasProgramadoService>());
    }

    /// <summary>Gasto programado mensual («Comida» / concepto, pagado con «Tarjeta»); con margen, de importe variable.</summary>
    private async Task<Guid> CrearGastoProgramado(Guid cuentaKash, decimal importe, DateTime fecha, string concepto = "Supermercado", decimal? margen = null)
    {
        var categoria = await CrearCategoria("Comida");
        var conceptoId = await CrearConcepto(concepto, categoria);
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var formaPago = FormaPago.Create(Nombre.CreateFromDatabase("Tarjeta"), UsuarioId.CreateFromDatabase(Usuario));
        var programado = GastoProgramado.Create(Cantidad.CreateFromDatabase(importe), fecha, ConceptoId.CreateFromDatabase(conceptoId), null,
            Frecuencia.CreateFromDatabase("Mensual"), null, CuentaId.CreateFromDatabase(cuentaKash), formaPago.Id,
            UsuarioId.CreateFromDatabase(Usuario), Guid.NewGuid().ToString());
        Assert.True(programado.ConfigurarImporte(margen is not null, margen).IsSuccess);
        programado.ClearDomainEvents();
        db.AddRange(formaPago, programado);
        await db.SaveChangesAsync();
        return programado.Id.Value;
    }

    private async Task<(ProgramadoOcurrenciaRecord? Ocurrencia, string? Huella)> OcurrenciaYHuella(Guid gastoProgramado)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var id = GastoProgramadoId.CreateFromDatabase(gastoProgramado);
        return (await db.ProgramadoOcurrencias.AsNoTracking().FirstOrDefaultAsync(o => o.ProgramadoId == gastoProgramado),
            await db.Set<GastoProgramado>().AsNoTracking().Where(g => g.Id == id).Select(g => g.Huella).FirstOrDefaultAsync());
    }

    // ---------- Confirmado por el banco ----------

    [Fact]
    public async Task Lo_apuntado_a_mano_que_el_banco_no_trae_se_avisa_y_lo_emparejado_queda_confirmado()
    {
        var (_, cuentaBancoId) = await ConectarYVincular();
        var cuenta = await CuentaKashVinculada();
        await CrearMovimientoBanco(cuentaBancoId, DateTime.Today.AddDays(-20)); // el banco cubre desde hace 20 días
        var sinBanco = await CrearGastoKash(cuenta, 7.5m, DateTime.Today.AddDays(-10));
        await CrearGastoKash(cuenta, 3m, DateTime.Today.AddDays(-2));            // reciente: aún puede llegar
        await CrearGastoKash(cuenta, 9m, DateTime.Today.AddDays(-40));           // anterior a lo que cubre el banco
        var mercadona = await CrearGastoKash(cuenta, 23.45m, DateTime.Today.AddDays(-1));
        await Banca(s => s.EmparejarPendientesAsync(Usuario));

        var sinConfirmar = (await Banca(s => s.GetSinConfirmarAsync(Usuario))).Value;

        Assert.Equal([sinBanco], sinConfirmar.Select(m => m.Id));
        Assert.Equal([mercadona], (await Banca(s => s.GetConfirmadosAsync(Usuario))).Value);
    }

    // ---------- Resolver el aviso de sin confirmar ----------

    [Fact]
    public async Task Los_candidatos_salen_en_cualquier_estado_con_el_importe_exacto_primero_y_su_duplicado()
    {
        var (_, cuentaBancoId) = await ConectarYVincular();
        var cuenta = await CuentaKashVinculada();
        var fecha = DateTime.Today.AddDays(-20);
        var apuntado = await CrearGastoKash(cuenta, 17.99m, fecha);
        var delBanco = await CrearGastoKash(cuenta, 17.99m, fecha.AddDays(5), await CrearConcepto("Tecnología", await CrearCategoria("Compras")));
        var sinParecidos = await CrearGastoKash(cuenta, 500m, fecha);
        var parecido = await CrearMovimientoBanco(cuentaBancoId, fecha, 18.50m);
        var aceptado = await CrearMovimientoBanco(cuentaBancoId, fecha.AddDays(5), 17.99m, BancaMovimientoRecord.EstadoAceptado, delBanco);
        var descartado = await CrearMovimientoBanco(cuentaBancoId, fecha.AddDays(4), 17.99m);
        var borrado = await CrearMovimientoBanco(cuentaBancoId, fecha.AddDays(-15), 17.99m, BancaMovimientoRecord.EstadoAceptado, Guid.NewGuid());
        await CrearMovimientoBanco(cuentaBancoId, fecha.AddDays(-16), 17.99m);              // demasiado lejos
        await CrearMovimientoBanco(cuentaBancoId, fecha, 25m);                              // importe demasiado distinto
        await CrearMovimientoBanco(cuentaBancoId, fecha, 17.99m, esGasto: false);           // otro tipo
        await CrearMovimientoBanco(cuentaBancoId, fecha, 17.99m, provisional: true);        // sin contabilizar
        await CrearMovimientoBanco(Guid.NewGuid(), fecha, 17.99m);                          // otra cuenta
        await CrearMovimientoBanco(cuentaBancoId, fecha, 17.99m, BancaMovimientoRecord.EstadoAceptado, await CrearTraspasoKash(cuenta, 17.99m, fecha));

        var candidatos = (await Banca(s => s.GetCandidatosAsync(Usuario, "gasto", apuntado))).Value;

        Assert.Equal([descartado, aceptado, borrado, parecido], candidatos.Select(c => c.Id));
        Assert.Equal((delBanco, "Tecnología", "Mi cuenta"), (candidatos[1].Duplicado!.Id, candidatos[1].Duplicado!.Descripcion, candidatos[1].Duplicado!.CuentaNombre));
        Assert.All(candidatos.Where(c => c.Id != aceptado), c => Assert.Null(c.Duplicado));
        Assert.Empty((await Banca(s => s.GetCandidatosAsync(Usuario, "gasto", sinParecidos))).Value);

    }

    [Theory]
    [InlineData(BancaMovimientoRecord.EstadoDescartado)]
    [InlineData(BancaMovimientoRecord.EstadoPendiente)]
    public async Task Enlazar_confirma_el_apuntado_sin_tocar_el_saldo_ni_crear_nada(string estado)
    {
        var (_, cuentaBancoId) = await ConectarYVincular();
        var cuenta = await CuentaKashVinculada();
        var fecha = DateTime.Today.AddDays(-10);
        var apuntado = await CrearGastoKash(cuenta, 17.99m, fecha);
        var delBanco = await CrearMovimientoBanco(cuentaBancoId, fecha.AddDays(-5), 18.50m, estado);
        var saldo = await SaldoKash(cuenta);
        Assert.Equal([apuntado], (await Banca(s => s.GetSinConfirmarAsync(Usuario))).Value.Select(m => m.Id));

        Assert.True((await Banca(s => s.EnlazarAsync(Usuario, "gasto", apuntado, delBanco, null))).IsSuccess);

        Assert.Empty((await Banca(s => s.GetSinConfirmarAsync(Usuario))).Value);
        Assert.Contains(apuntado, (await Banca(s => s.GetConfirmadosAsync(Usuario))).Value);
        Assert.DoesNotContain(delBanco.ToString(), (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Select(p => p.Id));
        Assert.Equal((saldo, 17.99m), (await SaldoKash(cuenta), await ImporteGasto(apuntado)));
        Assert.Empty(_creador.Creados);
        Assert.Equal("Banca.YaConfirmado", (await Banca(s => s.EnlazarAsync(Usuario, "gasto", apuntado, delBanco, null))).Error.Code);
    }

    [Theory]
    [InlineData(ConservarDuplicado.Apuntado, true)]   // lo creó el banco sin mover el saldo: el borrado no lo cambia
    [InlineData(ConservarDuplicado.Apuntado, false)]  // lo creó el banco moviendo el saldo: el borrado lo devuelve
    [InlineData(ConservarDuplicado.Existente, true)]  // se borra el apuntado a mano: siempre lo devuelve
    public async Task Al_enlazar_un_duplicado_se_conserva_el_elegido_y_el_saldo_cuadra(string conservar, bool saldoIncluido)
    {
        var (_, cuentaBancoId) = await ConectarYVincular();
        var cuenta = await CuentaKashVinculada();
        var fecha = DateTime.Today.AddDays(-10);
        await FijarSaldoEn(cuentaBancoId, saldoIncluido ? DateTime.Today : DateTime.Today.AddDays(-40));
        _despacharEventos = true;
        var apuntado = await CrearGastoKash(cuenta, 17.99m, fecha);
        var existente = await CrearGastoKash(cuenta, 17.99m, fecha.AddDays(5));
        var delBanco = await CrearMovimientoBanco(cuentaBancoId, fecha.AddDays(-1), 17.99m, BancaMovimientoRecord.EstadoAceptado, existente, auto: true);
        var ocurrencia = await CrearOcurrenciaCumplida(delBanco, existente);
        var saldo = await SaldoKash(cuenta);

        Assert.Equal("Banca.DuplicadoSinResolver", (await Banca(s => s.EnlazarAsync(Usuario, "gasto", apuntado, delBanco, null))).Error.Code);
        Assert.Equal((17.99m, 17.99m), (await ImporteGasto(apuntado), await ImporteGasto(existente)));

        Assert.True((await Banca(s => s.EnlazarAsync(Usuario, "gasto", apuntado, delBanco, conservar))).IsSuccess);

        var (queda, sobra) = conservar == ConservarDuplicado.Apuntado ? (apuntado, existente) : (existente, apuntado);
        Assert.Equal((17.99m, (decimal?)null), (await ImporteGasto(queda), await ImporteGasto(sobra)));
        Assert.Equal([queda], (await Banca(s => s.GetConfirmadosAsync(Usuario))).Value);
        Assert.Empty((await Banca(s => s.GetSinConfirmarAsync(Usuario))).Value);
        Assert.Equal(conservar == ConservarDuplicado.Apuntado && saldoIncluido ? saldo : saldo + 17.99m, await SaldoKash(cuenta));
        // Si se conserva el apuntado a mano, deja de poder deshacerse como automático (lo borraría).
        Assert.Equal(conservar == ConservarDuplicado.Existente, (await Banca(s => s.GetAutomaticosAsync(Usuario))).Value.Any(a => a.Id == delBanco));
        await using var scope = _sp.CreateAsyncScope();
        var fila = await scope.ServiceProvider.GetRequiredService<KashDbContext>().ProgramadoOcurrencias.SingleAsync(o => o.Id == ocurrencia);
        Assert.Equal((ProgramadoOcurrenciaRecord.EstadoCumplida, queda), (fila.Estado, fila.MovimientoKashId!.Value));
    }

    [Fact]
    public async Task Enlazar_y_verificar_rechazan_lo_ajeno_y_lo_que_no_encaja()
    {
        var (_, cuentaBancoId) = await ConectarYVincular();
        var fecha = DateTime.Today.AddDays(-10);
        var apuntado = await CrearGastoKash(await CuentaKashVinculada(), 17.99m, fecha);
        var delBanco = await CrearMovimientoBanco(cuentaBancoId, fecha, 17.99m);
        var ingreso = await CrearMovimientoBanco(cuentaBancoId, fecha, 17.99m, esGasto: false);
        var otraCuenta = await CrearMovimientoBanco(Guid.NewGuid(), fecha, 17.99m);

        Assert.Equal("General.NotFound", (await Banca(s => s.GetCandidatosAsync(Otro, "gasto", apuntado))).Error.Code);
        Assert.Equal("General.NotFound", (await Banca(s => s.EnlazarAsync(Otro, "gasto", apuntado, delBanco, null))).Error.Code);
        Assert.Equal("General.NotFound", (await Banca(s => s.EnlazarAsync(Usuario, "gasto", apuntado, Guid.NewGuid(), null))).Error.Code);
        Assert.Equal("General.NotFound", (await Banca(s => s.VerificarAsync(Otro, "gasto", apuntado))).Error.Code);
        Assert.Equal("Banca.NoEsCandidato", (await Banca(s => s.EnlazarAsync(Usuario, "gasto", apuntado, ingreso, null))).Error.Code);
        Assert.Equal("Banca.NoEsCandidato", (await Banca(s => s.EnlazarAsync(Usuario, "gasto", apuntado, otraCuenta, null))).Error.Code);
        Assert.Equal([apuntado], (await Banca(s => s.GetSinConfirmarAsync(Usuario))).Value.Select(m => m.Id));
    }

    [Fact]
    public async Task Verificar_quita_el_aviso_sin_darlo_por_confirmado_y_se_puede_deshacer()
    {
        var (_, cuentaBancoId) = await ConectarYVincular();
        var fecha = DateTime.Today.AddDays(-10);
        await CrearMovimientoBanco(cuentaBancoId, fecha.AddDays(-10));
        var apuntado = await CrearGastoKash(await CuentaKashVinculada(), 17.99m, fecha);

        Assert.True((await Banca(s => s.VerificarAsync(Usuario, "gasto", apuntado))).IsSuccess);
        Assert.True((await Banca(s => s.VerificarAsync(Usuario, "gasto", apuntado))).IsSuccess);
        Assert.Empty((await Banca(s => s.GetSinConfirmarAsync(Usuario))).Value);
        Assert.Empty((await Banca(s => s.GetConfirmadosAsync(Usuario))).Value);

        await Banca(s => s.QuitarVerificacionAsync(Otro, apuntado)); // otro usuario no la quita
        Assert.Empty((await Banca(s => s.GetSinConfirmarAsync(Usuario))).Value);
        await Banca(s => s.QuitarVerificacionAsync(Usuario, apuntado));
        Assert.Equal([apuntado], (await Banca(s => s.GetSinConfirmarAsync(Usuario))).Value.Select(m => m.Id));

        // Verificado, si el banco lo envía después se empareja igual.
        await Banca(s => s.VerificarAsync(Usuario, "gasto", apuntado));
        await CrearMovimientoBanco(cuentaBancoId, fecha, 17.99m, BancaMovimientoRecord.EstadoPendiente);
        await Banca(s => s.EmparejarPendientesAsync(Usuario));
        Assert.Equal([apuntado], (await Banca(s => s.GetConfirmadosAsync(Usuario))).Value);
    }

    // ---------- Pendientes de contabilizar ----------

    [Fact]
    public async Task Un_provisional_entra_marcado_y_se_quita_cuando_el_banco_lo_contabiliza()
    {
        _banco.Extra.Add(new("p:tx-3", DateTime.Today, -10m, "PAGO TARJETA", Provisional: true));
        var (conexionId, _) = await ConectarYVincular();
        Assert.True((await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion == "PAGO TARJETA").Provisional);

        _banco.Extra.Clear();
        _banco.Extra.Add(new("tx-3", DateTime.Today, -10m, "PAGO TARJETA"));
        await PermitirSincronizarYa(conexionId);
        await Banca(s => s.SincronizarTodasAsync());

        var pago = (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion == "PAGO TARJETA");
        Assert.False(pago.Provisional);
    }

    // ---------- Clasificar sin buscar ----------

    [Fact]
    public async Task La_bandeja_trae_el_comercio_como_proveedor_y_un_patron_para_la_regla()
    {
        _banco.Extra.Add(new("tx-amz", DateTime.Today, -30m, "AMAZON · PEDIDO 405-123"));
        await ConectarYVincular();

        var amazon = (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion.StartsWith("AMAZON"));

        Assert.Equal(("AMAZON", "AMAZON", "AMAZON"), (amazon.ProveedorNombre, amazon.PatronSugerido, amazon.Contraparte));
    }

    [Fact]
    public async Task Sin_regla_ni_historial_la_categoria_sale_del_tipo_de_comercio_si_el_usuario_la_tiene()
    {
        _banco.Extra.Add(new("tx-bar", DateTime.Today, -12m, "BAR PEPE · TPV", Mcc: "5812"));
        await CrearCategoria("Restaurantes");
        await ConectarYVincular();

        var bar = (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion.StartsWith("BAR PEPE"));

        Assert.Equal("Restaurantes", bar.CategoriaNombre);
    }

    [Fact]
    public async Task Al_clasificar_igual_dos_veces_el_mismo_comercio_Kash_crea_la_regla()
    {
        _banco.Extra.Add(new("tx-amz-1", DateTime.Today, -30m, "AMAZON · PEDIDO 1"));
        _banco.Extra.Add(new("tx-amz-2", DateTime.Today, -15m, "AMAZON · PEDIDO 2"));
        await ConectarYVincular();
        var amazon = (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Where(p => p.Descripcion.StartsWith("AMAZON")).ToList();

        var primera = await Banca(s => s.ConfirmarPendientesAsync(Usuario, [Confirmar(amazon[0]) with { CategoriaNombre = "Compras", ConceptoNombre = "Online" }], aprender: true));
        var segunda = await Banca(s => s.ConfirmarPendientesAsync(Usuario, [Confirmar(amazon[1]) with { CategoriaNombre = "Compras", ConceptoNombre = "Online" }], aprender: true));

        Assert.Empty(primera.Value.ReglasCreadas ?? []);
        Assert.Equal(["AMAZON → Compras"], segunda.Value.ReglasCreadas);
        await using var scope = _sp.CreateAsyncScope();
        var regla = await scope.ServiceProvider.GetRequiredService<KashDbContext>().Set<ReglaCategorizacion>().SingleAsync();
        Assert.Equal(("AMAZON", "gasto"), (regla.Patron, regla.Tipo));
    }

    [Theory]
    [InlineData("Compras", 1)]  // siempre igual: se sugiere
    [InlineData("Ocio", 0)]     // clasificado de dos formas: no
    public async Task Sugiere_reglas_solo_para_comercios_clasificados_siempre_igual(string segundaCategoria, int esperadas)
    {
        _banco.Extra.Add(new("tx-amz-1", DateTime.Today, -30m, "AMAZON · PEDIDO 1"));
        _banco.Extra.Add(new("tx-amz-2", DateTime.Today, -15m, "AMAZON · PEDIDO 2"));
        await ConectarYVincular();
        var amazon = (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Where(p => p.Descripcion.StartsWith("AMAZON")).ToList();
        await Banca(s => s.ConfirmarPendientesAsync(Usuario, [
            Confirmar(amazon[0]) with { CategoriaNombre = "Compras", ConceptoNombre = "Online" },
            Confirmar(amazon[1]) with { CategoriaNombre = segundaCategoria, ConceptoNombre = "Online" }]));

        var sugerencias = (await Banca(s => s.GetSugerenciasReglasAsync(Usuario))).Value;

        Assert.Equal(esperadas, sugerencias.Count);
        if (esperadas == 1)
            Assert.Equal(("AMAZON", "gasto", "Compras", "Online", "AMAZON", 2), (sugerencias[0].Patron, sugerencias[0].Tipo, sugerencias[0].CategoriaNombre, sugerencias[0].ConceptoNombre, sugerencias[0].ProveedorNombre, sugerencias[0].Veces));
    }

    [Fact]
    public async Task Al_emparejar_se_anota_como_lo_tenia_clasificado_el_usuario()
    {
        await ConectarYVincular();
        var categoria = await CrearCategoria("Alimentación");
        var concepto = await CrearConcepto("Supermercado", categoria);
        await CrearGastoKash(await CuentaKashVinculada(), 23.45m, DateTime.Today, concepto);

        await Banca(s => s.EmparejarPendientesAsync(Usuario));

        await using var scope = _sp.CreateAsyncScope();
        var mercadona = await scope.ServiceProvider.GetRequiredService<KashDbContext>().BancaMovimientos.SingleAsync(m => m.Descripcion == "COMPRA MERCADONA");
        Assert.Equal(("Alimentación", "Supermercado"), (mercadona.CategoriaNombre, mercadona.ConceptoNombre));
    }

    // ---------- Traspasos con cuentas sin banco vinculado ----------

    [Fact]
    public async Task Si_la_descripcion_nombra_otra_cuenta_tuya_se_propone_como_traspaso_y_no_se_acepta_solo()
    {
        _banco.Extra.Add(new("tx-tr", DateTime.Today, -1076.59m, "TRANSFERENCIA REALIZADA · TRADE REPUBLIC BANK GMBH"));
        _reglas.Reglas.Add(new ReglaCategorizacionDto { Id = Guid.NewGuid(), Patron = "transferencia", Tipo = "gasto", CategoriaNombre = "Trabajo", Activo = true });
        var trade = await CrearCuentaKash(Usuario, "Efectivo Trade Republic");
        await ConectarYVincular(prepararCuenta: async _ => await Banca(s => s.SetAutoAceptarAsync(Usuario, true)));

        var pendientes = (await Banca(s => s.GetPendientesAsync(Usuario))).Value;

        var transferencia = pendientes.Single(p => p.Descripcion.StartsWith("TRANSFERENCIA"));
        Assert.Equal((trade, "Efectivo Trade Republic"), (transferencia.TraspasoCuentaId, transferencia.TraspasoCuentaNombre));
        Assert.DoesNotContain(_creador.Creados, c => c.Descripcion!.StartsWith("TRANSFERENCIA")); // con regla, pero no se crea como gasto
        Assert.Null(pendientes.Single(p => p.Descripcion == "COMPRA MERCADONA").TraspasoCuentaId);
    }

    [Theory]
    [InlineData(false, 2576.59)] // Trade Republic no lo tenía: suma
    [InlineData(true, 1500)]     // su saldo ya lo incluía: no se toca
    public async Task Un_pendiente_suelto_se_acepta_como_traspaso_a_una_cuenta_sin_banco(bool otroLadoIncluido, decimal saldoTrade)
    {
        _banco.Extra.Add(new("tx-tr", DateTime.Today, -1076.59m, "TRANSFERENCIA REALIZADA · TRADE REPUBLIC BANK GMBH"));
        var trade = await CrearCuentaKash(Usuario, "Efectivo Trade Republic");
        await ConectarYVincular();
        var pendiente = (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion.StartsWith("TRANSFERENCIA"));

        var r = await Banca(s => s.ConfirmarTraspasoUnLadoAsync(Usuario, Guid.Parse(pendiente.Id), trade, otroLadoIncluido));

        Assert.True(r.IsSuccess);
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var traspaso = await db.Set<Traspaso>().SingleAsync();
        Assert.Equal((trade, 1076.59m), (traspaso.CuentaDestinoId.Value, traspaso.Importe.Valor));
        var saldos = await db.Set<Cuenta>().ToDictionaryAsync(c => c.Nombre.Value, c => c.Saldo.Valor);
        Assert.Equal(1523.40m, saldos["Mi cuenta"]); // del día del saldo fijado: ya estaba dentro
        Assert.Equal(saldoTrade, saldos["Efectivo Trade Republic"]);
        Assert.Empty(_creador.Creados);
        Assert.DoesNotContain((await Banca(s => s.GetPendientesAsync(Usuario))).Value, p => p.Id == pendiente.Id);
    }

    [Fact]
    public async Task Un_gasto_ya_creado_se_convierte_en_traspaso()
    {
        await ConectarYVincular();
        var miCuenta = await CuentaKashVinculada();
        var trade = await CrearCuentaKash(Usuario, "Efectivo Trade Republic");
        var gasto = await CrearGastoKash(miCuenta, 50m, DateTime.Today);

        Assert.Equal("General.NotFound", (await Banca(s => s.ConvertirEnTraspasoAsync(Otro, "gasto", gasto, trade, false))).Error.Code);
        Assert.Equal("Banca.NoEsTraspaso", (await Banca(s => s.ConvertirEnTraspasoAsync(Usuario, "gasto", gasto, miCuenta, false))).Error.Code);
        var r = await Banca(s => s.ConvertirEnTraspasoAsync(Usuario, "gasto", gasto, trade, false));

        Assert.True(r.IsSuccess);
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        Assert.False(await db.Set<Gasto>().AnyAsync()); // a la papelera
        var traspaso = await db.Set<Traspaso>().SingleAsync();
        Assert.Equal((miCuenta, trade, 50m), (traspaso.CuentaOrigenId.Value, traspaso.CuentaDestinoId.Value, traspaso.Importe.Valor));
    }

    // ---------- Traspasos entre cuentas propias ----------

    [Fact]
    public async Task Una_salida_y_una_entrada_del_mismo_importe_en_otra_cuenta_se_proponen_como_traspaso()
    {
        var (conexionId, _) = await ConectarYVincular();
        var entrada = await CrearEntradaEnOtraCuenta(conexionId, 23.45m, DateTime.Today.AddDays(-1));

        var pendientes = (await Banca(s => s.GetPendientesAsync(Usuario))).Value;

        var mercadona = pendientes.Single(p => p.Descripcion == "COMPRA MERCADONA");
        Assert.Equal(entrada.ToString(), mercadona.TraspasoConId);
        Assert.Equal(mercadona.Id, pendientes.Single(p => p.Id == entrada.ToString()).TraspasoConId);
        Assert.Null(pendientes.Single(p => p.Descripcion == "NOMINA EMPRESA").TraspasoConId); // 1500 no tiene pareja
    }

    [Fact]
    public async Task Confirmar_traspaso_crea_uno_solo_y_cada_lado_respeta_el_saldo_fijado()
    {
        var (conexionId, _) = await ConectarYVincular(); // "Mi cuenta": saldo fijado hoy con el del banco
        var entrada = await CrearEntradaEnOtraCuenta(conexionId, 23.45m, DateTime.Today); // "Ahorro": 1500, sin fijar
        var salida = Guid.Parse((await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion == "COMPRA MERCADONA").Id);

        var r = await Banca(s => s.ConfirmarTraspasoAsync(Usuario, salida, entrada));

        Assert.True(r.IsSuccess);
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var traspaso = await db.Set<Traspaso>().SingleAsync();
        Assert.Equal(23.45m, traspaso.Importe.Valor);
        var saldos = await db.Set<Cuenta>().ToDictionaryAsync(c => c.Nombre.Value, c => c.Saldo.Valor);
        Assert.Equal(1523.40m, saldos["Mi cuenta"]); // la salida ya estaba dentro del saldo del banco
        Assert.Equal(1523.45m, saldos["Ahorro"]);     // la entrada no: suma
        Assert.Empty(_creador.Creados); // ni gasto ni ingreso
        Assert.Equal(["NOMINA EMPRESA"], (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Select(p => p.Descripcion));
    }

    [Fact]
    public async Task Confirmar_traspaso_con_importes_distintos_se_rechaza()
    {
        var (conexionId, _) = await ConectarYVincular();
        var entrada = await CrearEntradaEnOtraCuenta(conexionId, 99m, DateTime.Today);
        var salida = Guid.Parse((await Banca(s => s.GetPendientesAsync(Usuario))).Value.Single(p => p.Descripcion == "COMPRA MERCADONA").Id);

        Assert.Equal("Banca.NoEsTraspaso", (await Banca(s => s.ConfirmarTraspasoAsync(Usuario, salida, entrada))).Error.Code);
        Assert.Equal("General.NotFound", (await Banca(s => s.ConfirmarTraspasoAsync(Otro, salida, entrada))).Error.Code);
    }

    [Fact]
    public async Task Sesion_caducada_en_Enable_Banking_deja_la_conexion_caducada()
    {
        var (conexionId, _) = await ConectarYVincular();
        await PermitirSincronizarYa(conexionId);
        _banco.SesionCaducada = true;

        await Banca(s => s.SincronizarTodasAsync());

        Assert.Equal("caducada", (await Banca(s => s.GetConexionesAsync(Usuario))).Value.Single().Estado);
    }

    [Fact]
    public async Task Limite_diario_del_banco_bloquea_la_conexion_hasta_manana_sin_volver_a_llamar()
    {
        var (conexionId, _) = await ConectarYVincular();
        await PermitirSincronizarYa(conexionId);
        _banco.LimiteExcedido = true;

        Assert.True((await Banca(s => s.SincronizarAsync(Usuario, conexionId))).IsSuccess);
        await Banca(s => s.EjecutarSincronizacionEnSegundoPlanoAsync(Usuario, conexionId));
        var estado = (await Banca(s => s.GetSincronizacionAsync(Usuario, conexionId))).Value;

        Assert.Equal("fallida", estado.Estado);
        Assert.Equal(BancaErrors.LimiteBancoAlcanzado.Message, estado.Error);
        Assert.Equal(DateTime.UtcNow.Date.AddDays(1), estado.BloqueadaHasta);

        var lecturas = _banco.Lecturas;
        await PermitirSincronizarYa(conexionId, mantenerBloqueo: true);
        var reintento = await Banca(s => s.SincronizarAsync(Usuario, conexionId));
        await Banca(s => s.SincronizarTodasAsync());

        Assert.Equal("Banca.LimiteBancoAlcanzado", reintento.Error.Code);
        Assert.Equal(lecturas, _banco.Lecturas);
    }

    [Fact]
    public async Task Job_horario_solo_lee_las_conexiones_a_las_que_les_toca_e_informa_de_la_proxima()
    {
        var (conexionId, _) = await ConectarYVincular(); // su SincronizarTodasAsync ya hizo la primera lectura
        var lecturas = _banco.Lecturas;

        await Banca(s => s.SincronizarTodasAsync());
        Assert.Equal(lecturas, _banco.Lecturas); // hace menos de 6 horas: no toca

        var conexion = (await Banca(s => s.GetConexionesAsync(Usuario))).Value.Single();
        var esperada = conexion.UltimaSincronizacion!.Value.AddHours(6);
        Assert.NotNull(conexion.ProximaSincronizacion);
        Assert.Equal(0, conexion.ProximaSincronizacion!.Value.Minute);
        Assert.InRange(conexion.ProximaSincronizacion.Value, esperada, esperada.AddHours(1));
        Assert.Equal(conexion.ProximaSincronizacion, (await Banca(s => s.GetSincronizacionAsync(Usuario, conexionId))).Value.ProximaSincronizacion);

        await PermitirSincronizarYa(conexionId);
        await Banca(s => s.SincronizarTodasAsync());
        Assert.Equal(lecturas + 2, _banco.Lecturas); // saldo + movimientos de la única cuenta vinculada
        Assert.Equal("completada", (await Banca(s => s.GetSincronizacionAsync(Usuario, conexionId))).Value.Estado);
    }

    [Fact]
    public async Task Tras_un_fallo_el_job_espera_6_horas_antes_de_reintentar()
    {
        var (conexionId, _) = await ConectarYVincular();
        await PermitirSincronizarYa(conexionId);
        _banco.LimiteExcedido = true;
        await Banca(s => s.SincronizarTodasAsync());

        // Aunque el bloqueo ya no estuviera, el fallo reciente impide reintentar en la siguiente hora.
        await using (var scope = _sp.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<KashDbContext>().BancaConexiones.Where(c => c.Id == conexionId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.SincronizacionBloqueadaHasta, (DateTime?)null));
        }
        var lecturas = _banco.Lecturas;
        await Banca(s => s.SincronizarTodasAsync());

        Assert.Equal(lecturas, _banco.Lecturas);
        Assert.Equal("fallida", (await Banca(s => s.GetSincronizacionAsync(Usuario, conexionId))).Value.Estado);
    }

    [Fact]
    public async Task Sin_cuentas_vinculadas_no_hay_proxima_sincronizacion()
    {
        await Configurar(Usuario);
        await Banca(s => s.IniciarConexionAsync(Usuario, "Mock ASPSP", "ES"));
        await Banca(s => s.CompletarConexionAsync(Usuario, "code", _banco.Auth!.State));

        await Banca(s => s.SincronizarTodasAsync());

        Assert.Null((await Banca(s => s.GetConexionesAsync(Usuario))).Value.Single().ProximaSincronizacion);
        Assert.Equal(0, _banco.Lecturas);
    }

    [Fact]
    public async Task Sincronizar_de_nuevo_antes_de_6_horas_da_429()
    {
        var (conexionId, _) = await ConectarYVincular();
        await using (var scope = _sp.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<KashDbContext>().BancaConexiones.Where(c => c.Id == conexionId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.UltimaSincronizacion, DateTime.UtcNow.AddHours(-5)));
        }

        Assert.Equal("Banca.SincronizacionReciente", (await Banca(s => s.SincronizarAsync(Usuario, conexionId))).Error.Code);

        await PermitirSincronizarYa(conexionId);
        Assert.True((await Banca(s => s.SincronizarAsync(Usuario, conexionId))).IsSuccess);
    }

    [Fact]
    public async Task Un_usuario_no_puede_tocar_nada_de_otro()
    {
        var (conexionId, cuentaBancoId) = await ConectarYVincular();
        var pendientes = (await Banca(s => s.GetPendientesAsync(Usuario))).Value;
        await Configurar(Otro);

        Assert.Empty((await Banca(s => s.GetConexionesAsync(Otro))).Value);
        Assert.Empty((await Banca(s => s.GetPendientesAsync(Otro))).Value);
        Assert.Equal("General.NotFound", (await Banca(s => s.VincularCuentaAsync(Otro, cuentaBancoId, null))).Error.Code);
        Assert.Equal("General.NotFound", (await Banca(s => s.SincronizarAsync(Otro, conexionId))).Error.Code);
        Assert.Equal("General.NotFound", (await Banca(s => s.BorrarConexionAsync(Otro, conexionId))).Error.Code);
        Assert.Equal(2, (await Banca(s => s.ConfirmarPendientesAsync(Otro, pendientes.Select(Confirmar).ToList()))).Value.Fallidos);
        Assert.Equal(0, (await Banca(s => s.DescartarPendientesAsync(Otro, pendientes.Select(p => Guid.Parse(p.Id)).ToList()))).Value);
        Assert.Empty(_creador.Creados);
        Assert.Equal(2, (await Banca(s => s.GetPendientesAsync(Usuario))).Value.Count);
    }

    [Fact]
    public async Task Vincular_con_la_cuenta_de_Kash_de_otro_usuario_da_404()
    {
        await Configurar(Usuario);
        await Banca(s => s.IniciarConexionAsync(Usuario, "Mock ASPSP", "ES"));
        var conexion = (await Banca(s => s.CompletarConexionAsync(Usuario, "code", _banco.Auth!.State))).Value;
        var ajena = await CrearCuentaKash(Otro, "Ajena");

        var r = await Banca(s => s.VincularCuentaAsync(Usuario, conexion.Cuentas[0].CuentaBancoId, ajena));

        Assert.Equal("General.NotFound", r.Error.Code);
    }

    [Fact]
    public void El_iban_se_enmascara()
        => Assert.Equal("ES12 **** **** **** 7890", BancaService.EnmascararIban("ES12 2100 1234 5612 3456 7890"));

    // ---------- Helpers ----------

    private async Task<T> Banca<T>(Func<BancaService, Task<T>> accion)
    {
        await using var scope = _sp.CreateAsyncScope();
        return await accion(scope.ServiceProvider.GetRequiredService<BancaService>());
    }

    private async Task Banca(Func<BancaService, Task> accion)
    {
        await using var scope = _sp.CreateAsyncScope();
        await accion(scope.ServiceProvider.GetRequiredService<BancaService>());
    }

    private async Task Configurar(Guid usuario)
        => Assert.True((await Banca(s => s.GuardarConfiguracionAsync(usuario, $"app-{usuario}", ClavePem))).IsSuccess);

    /// <summary>Configura, conecta el Mock ASPSP, vincula su cuenta a una de Kash y sincroniza.</summary>
    private async Task<(Guid ConexionId, Guid CuentaBancoId)> ConectarYVincular(Func<Guid, Task>? prepararCuenta = null)
    {
        await Configurar(Usuario);
        await Banca(s => s.IniciarConexionAsync(Usuario, "Mock ASPSP", "ES"));
        var conexionInicial = (await Banca(s => s.CompletarConexionAsync(Usuario, "code", _banco.Auth!.State))).Value;
        await Banca(s => s.EjecutarSincronizacionEnSegundoPlanoAsync(Usuario, conexionInicial.Id));
        var conexion = (await Banca(s => s.GetConexionesAsync(Usuario))).Value.Single();
        // Sin cuentas vinculadas no se gasta ningún acceso del banco.
        Assert.Equal(("activa", "ES12 **** **** **** 7890", (decimal?)null), (conexion.Estado, conexion.Cuentas[0].IbanEnmascarado, conexion.Cuentas[0].SaldoBanco));
        Assert.Equal(0, _banco.Lecturas);
        Assert.Null(conexion.UltimaSincronizacion);

        var cuentaBancoId = conexion.Cuentas[0].CuentaBancoId;
        var cuentaKash = await CrearCuentaKash(Usuario, "Mi cuenta");
        if (prepararCuenta is not null) await prepararCuenta(cuentaKash);
        Assert.True((await Banca(s => s.VincularCuentaAsync(Usuario, cuentaBancoId, cuentaKash))).IsSuccess);
        await Banca(s => s.SincronizarTodasAsync());
        Assert.Equal(1523.40m, (await Banca(s => s.GetConexionesAsync(Usuario))).Value.Single().Cuentas[0].SaldoBanco);
        return (conexion.Id, cuentaBancoId);
    }

    /// <summary>Simula que la última sincronización fue hace más de 6 horas (y, salvo que se pida, quita el bloqueo).</summary>
    private async Task PermitirSincronizarYa(Guid conexionId, bool mantenerBloqueo = false)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        await db.BancaConexiones.Where(c => c.Id == conexionId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UltimaSincronizacion, DateTime.UtcNow.AddHours(-7)));
        if (!mantenerBloqueo)
            await db.BancaConexiones.Where(c => c.Id == conexionId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.SincronizacionBloqueadaHasta, (DateTime?)null));
    }

    /// <summary>Segunda cuenta del banco vinculada a una cuenta "Ahorro" (1500) con un ingreso pendiente.</summary>
    private async Task<Guid> CrearEntradaEnOtraCuenta(Guid conexionId, decimal importe, DateTime fecha)
    {
        var ahorro = await CrearCuentaKash(Usuario, "Ahorro");
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var cuenta = new BancaCuentaRecord { Id = Guid.NewGuid(), ConexionId = conexionId, UsuarioId = Usuario, AccountUid = "uid-2", Nombre = "Ahorro", CuentaKashId = ahorro };
        var movimiento = new BancaMovimientoRecord
        {
            Id = Guid.NewGuid(), UsuarioId = Usuario, CuentaBancoId = cuenta.Id, ClaveExterna = "tx-ahorro", Fecha = fecha,
            Descripcion = "TRASPASO RECIBIDO", Importe = importe, EsGasto = false, FechaLectura = DateTime.UtcNow
        };
        db.AddRange(cuenta, movimiento);
        await db.SaveChangesAsync();
        return movimiento.Id;
    }

    private async Task<Guid> CuentaKashVinculada()
        => (await Banca(s => s.GetConexionesAsync(Usuario))).Value.Single().Cuentas[0].CuentaKashId!.Value;

    private async Task<Guid> CrearCategoria(string nombre)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var categoria = Categoria.Create(Nombre.CreateFromDatabase(nombre), UsuarioId.CreateFromDatabase(Usuario));
        db.Add(categoria);
        await db.SaveChangesAsync();
        return categoria.Id.Value;
    }

    private async Task<Guid> CrearConcepto(string nombre, Guid categoria)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var concepto = Concepto.Create(Nombre.CreateFromDatabase(nombre), CategoriaId.CreateFromDatabase(categoria), UsuarioId.CreateFromDatabase(Usuario));
        db.Add(concepto);
        await db.SaveChangesAsync();
        return concepto.Id.Value;
    }

    private async Task<Guid> CrearGastoKash(Guid cuentaKash, decimal importe, DateTime fecha, Guid? concepto = null)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var gasto = Gasto.Create(Cantidad.CreateFromDatabase(importe), FechaRegistro.CreateFromDatabase(fecha), ConceptoId.CreateFromDatabase(concepto ?? Guid.NewGuid()),
            null, null, CuentaId.CreateFromDatabase(cuentaKash), FormaPagoId.CreateFromDatabase(Guid.NewGuid()), UsuarioId.CreateFromDatabase(Usuario), null);
        db.Add(gasto);
        await db.SaveChangesAsync();
        return gasto.Id.Value;
    }

    /// <summary>Un movimiento ya leído del banco; por defecto descartado, que solo sirve para que la cuenta "cubra" esa fecha.</summary>
    private async Task<Guid> CrearMovimientoBanco(Guid cuentaBancoId, DateTime fecha, decimal importe = 1m, string estado = BancaMovimientoRecord.EstadoDescartado,
        Guid? kashId = null, bool esGasto = true, bool provisional = false, bool auto = false)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var movimiento = new BancaMovimientoRecord
        {
            Id = Guid.NewGuid(), UsuarioId = Usuario, CuentaBancoId = cuentaBancoId, ClaveExterna = $"antiguo-{Guid.NewGuid()}", Fecha = fecha,
            Descripcion = "ANTIGUO", Importe = importe, EsGasto = esGasto, Estado = estado, FechaLectura = DateTime.UtcNow,
            MovimientoKashId = kashId, Provisional = provisional, AceptadoAuto = auto
        };
        db.BancaMovimientos.Add(movimiento);
        await db.SaveChangesAsync();
        return movimiento.Id;
    }

    private async Task<Guid> CrearTraspasoKash(Guid origen, decimal importe, DateTime fecha)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var traspaso = Traspaso.Create(CuentaId.CreateFromDatabase(origen), CuentaId.CreateFromDatabase(Guid.NewGuid()), Cantidad.CreateFromDatabase(importe),
            FechaRegistro.CreateFromDatabase(fecha), UsuarioId.CreateFromDatabase(Usuario), null);
        traspaso.ClearDomainEvents();
        db.Add(traspaso);
        await db.SaveChangesAsync();
        return traspaso.Id.Value;
    }

    private async Task<Guid> CrearOcurrenciaCumplida(Guid movimientoBanco, Guid movimientoKash)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var ocurrencia = new ProgramadoOcurrenciaRecord
        {
            Id = Guid.NewGuid(), UsuarioId = Usuario, TipoProgramado = TipoProgramado.Gasto, ProgramadoId = Guid.NewGuid(), FechaPrevista = DateTime.Today,
            VentanaDesde = DateTime.Today, VentanaHasta = DateTime.Today, Estado = ProgramadoOcurrenciaRecord.EstadoCumplida,
            MovimientoKashId = movimientoKash, BancaMovimientoId = movimientoBanco, FechaActualizacion = DateTime.UtcNow
        };
        db.Add(ocurrencia);
        await db.SaveChangesAsync();
        return ocurrencia.Id;
    }

    private async Task<decimal> SaldoKash(Guid cuenta)
    {
        await using var scope = _sp.CreateAsyncScope();
        var id = CuentaId.CreateFromDatabase(cuenta);
        return (await scope.ServiceProvider.GetRequiredService<KashDbContext>().Set<Cuenta>().SingleAsync(c => c.Id == id)).Saldo.Valor;
    }

    /// <summary>null si está en la papelera.</summary>
    private async Task<decimal?> ImporteGasto(Guid gasto)
    {
        await using var scope = _sp.CreateAsyncScope();
        var id = GastoId.CreateFromDatabase(gasto);
        return (await scope.ServiceProvider.GetRequiredService<KashDbContext>().Set<Gasto>().FirstOrDefaultAsync(g => g.Id == id))?.Importe.Valor;
    }

    private async Task FijarSaldoEn(Guid cuentaBancoId, DateTime fecha)
    {
        await using var scope = _sp.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<KashDbContext>().BancaCuentas.Where(c => c.Id == cuentaBancoId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.SaldoFijadoEn, fecha));
    }

    private async Task<Guid> CrearCuentaKash(Guid usuario, string nombre)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var cuenta = Cuenta.Create(Nombre.CreateFromDatabase(nombre), Cantidad.CreateFromDatabase(1500), UsuarioId.CreateFromDatabase(usuario));
        db.Add(cuenta);
        await db.SaveChangesAsync();
        return cuenta.Id.Value;
    }

    private static MovimientoBancoConfirmar Confirmar(MovimientoBancoPendiente p) => new(
        Guid.Parse(p.Id), p.Fecha, p.Descripcion, p.Importe, p.Tipo, p.CuentaNombre, p.CategoriaNombre, p.ConceptoNombre, p.FormaPagoNombre, p.ProveedorNombre);

    private sealed record LlamadaAuth(string Banco, string Pais, DateTimeOffset ValidaHasta, string UrlRetorno, string State);

    private sealed class PushFalso : IPushService
    {
        public List<(Guid UsuarioId, NotificacionPush Notificacion)> Enviadas { get; } = [];
        public string? ClavePublica => "clave";
        public Task<SergioIzq.Domain.Kernel.Abstractions.Results.Result> SuscribirAsync(Guid usuarioId, PushSuscripcionDatos datos, string? userAgent, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SergioIzq.Domain.Kernel.Abstractions.Results.Result> DesuscribirAsync(Guid usuarioId, string endpoint, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> EnviarAsync(Guid usuarioId, NotificacionPush notificacion, CancellationToken ct = default)
        {
            Enviadas.Add((usuarioId, notificacion));
            return Task.FromResult(1);
        }
        public Task<int> EnviarUnaVezAsync(Guid usuarioId, string clave, NotificacionPush notificacion, CancellationToken ct = default) => EnviarAsync(usuarioId, notificacion, ct);
        public Task<SergioIzq.Domain.Kernel.Abstractions.Results.Result> EnviarPruebaAsync(Guid usuarioId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PreferenciasPush> GetPreferenciasAsync(Guid usuarioId, CancellationToken ct = default) => Task.FromResult(new PreferenciasPush(true, true, true, true));
        public Task<SergioIzq.Domain.Kernel.Abstractions.Results.Result> GuardarPreferenciasAsync(Guid usuarioId, PreferenciasPush preferencias, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class BackgroundJobFalso : IBackgroundJobClient
    {
        public int Creados { get; private set; }
        public bool FallarCreacion { get; set; }

        public string Create(Hangfire.Common.Job job, Hangfire.States.IState state)
        {
            if (FallarCreacion)
                throw new BackgroundJobClientException("No se pudo crear el trabajo.", new InvalidOperationException());

            Creados++;
            return $"job-{Creados}";
        }

        public bool ChangeState(string jobId, Hangfire.States.IState state, string? expectedState) => true;
    }

    /// <summary>Enable Banking simulado: un banco (Mock ASPSP, 180 días), una cuenta y dos movimientos.</summary>
    private sealed class EnableBankingFalso : IEnableBankingClient
    {
        public bool RechazarAplicacion { get; set; }
        public bool SesionCaducada { get; set; }
        public string? UltimoKid { get; private set; }
        public LlamadaAuth? Auth { get; private set; }

        public Task<string> GetNombreAplicacionAsync(EnableBankingCredenciales c, CancellationToken ct = default)
        {
            UltimoKid = c.ApplicationId;
            return RechazarAplicacion
                ? throw new EnableBankingException(401, "UNAUTHORIZED_ACCESS", "Invalid JWT")
                : Task.FromResult("Mi Kash");
        }

        public Task<IReadOnlyList<AspspInfo>> GetBancosAsync(EnableBankingCredenciales c, string pais, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AspspInfo>>([new AspspInfo("Mock ASPSP", "ES", null, 180 * 86400L)]);

        public Task<string> IniciarAutorizacionAsync(EnableBankingCredenciales c, string banco, string pais, DateTimeOffset validaHasta, string urlRetorno, string state, CancellationToken ct = default)
        {
            Auth = new LlamadaAuth(banco, pais, validaHasta, urlRetorno, state);
            return Task.FromResult("https://banco.test/autorizar");
        }

        public Task<SesionBanco> CrearSesionAsync(EnableBankingCredenciales c, string code, CancellationToken ct = default)
            => Task.FromResult(new SesionBanco("sesion-1", DateTimeOffset.UtcNow.AddDays(180), "Mock ASPSP", "ES",
                [new CuentaSesion("uid-1", "Cuenta Nómina", "ES1221001234561234567890", "EUR")]));

        public Task CerrarSesionAsync(EnableBankingCredenciales c, string sessionId, CancellationToken ct = default) => Task.CompletedTask;

        public bool LimiteExcedido { get; set; }
        /// <summary>Movimientos que se añaden a los dos de siempre.</summary>
        public List<TransaccionBanco> Extra { get; } = [];
        /// <summary>Llamadas de lectura (saldo + movimientos) que gastan accesos del límite diario del banco.</summary>
        public int Lecturas { get; private set; }

        public Task<SaldoBanco?> GetSaldoAsync(EnableBankingCredenciales c, string cuentaUid, CancellationToken ct = default)
        {
            Lecturas++;
            if (LimiteExcedido)
                throw new EnableBankingException(429, "ASPSP_RATE_LIMIT_EXCEEDED", "[HUB046] Allowed number of accesses exceeded for consent.");
            return SesionCaducada
                ? throw new EnableBankingException(401, "EXPIRED_SESSION", "Session expired")
                : Task.FromResult<SaldoBanco?>(new SaldoBanco(1523.40m, DateTimeOffset.UtcNow));
        }

        public Task<IReadOnlyList<TransaccionBanco>> GetMovimientosAsync(EnableBankingCredenciales c, string cuentaUid, DateOnly desde, CancellationToken ct = default)
        {
            Lecturas++;
            if (LimiteExcedido)
                throw new EnableBankingException(429, "ASPSP_RATE_LIMIT_EXCEEDED", "[HUB046] Allowed number of accesses exceeded for consent.");
            return Task.FromResult<IReadOnlyList<TransaccionBanco>>(
            [
                new("tx-1", DateTime.Today, -23.45m, "COMPRA MERCADONA"),
                new("tx-2", DateTime.Today.AddDays(-1), 1500m, "NOMINA EMPRESA"),
                .. Extra,
            ]);
        }
    }

    private sealed class CreadorFalso : IMovimientoBulkCreator
    {
        public List<MovimientoACrear> Creados { get; } = [];
        /// <summary>aplicarSaldo de cada llamada (la bandeja confirma de uno en uno).</summary>
        public List<bool> AplicarSaldo { get; } = [];

        public Task<BulkCreateResult> CrearAsync(Guid usuarioId, IReadOnlyList<MovimientoACrear> movimientos, CancellationToken cancellationToken = default, bool aplicarSaldo = true)
        {
            Creados.AddRange(movimientos);
            AplicarSaldo.Add(aplicarSaldo);
            var gastos = movimientos.Count(m => m.EsGasto);
            return Task.FromResult(new BulkCreateResult(gastos, movimientos.Count - gastos, 0, [],
                movimientos.Where(m => m.EsGasto).Select(_ => Guid.NewGuid()).ToList(),
                movimientos.Where(m => !m.EsGasto).Select(_ => Guid.NewGuid()).ToList()));
        }
    }

    private sealed class SinDuplicados : IMovimientoDuplicadoChecker
    {
        public Task<bool> ExisteGastoAsync(Guid u, DateTime f, decimal i, string? d, string? c, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> ExisteIngresoAsync(Guid u, DateTime f, decimal i, string? d, string? c, CancellationToken ct = default) => Task.FromResult(false);
        public Task<HashSet<string>> CargarClavesExistentesAsync(Guid u, string? c, DateTime desde, DateTime hasta, CancellationToken ct = default) => Task.FromResult(new HashSet<string>());
    }

    private sealed class ReglasFalsas : IReglaCategorizacionReadRepository
    {
        public List<ReglaCategorizacionDto> Reglas { get; } = [];

        public Task<IEnumerable<ReglaCategorizacionDto>> GetActivasOrdenadasAsync(Guid usuarioId, CancellationToken cancellationToken = default)
            => Task.FromResult<IEnumerable<ReglaCategorizacionDto>>(Reglas);
    }

    private sealed class UsuarioFijo(Guid id) : IUserContext
    {
        public Guid? UserId => id;
    }
}
