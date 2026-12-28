using Kash.Application.Features.Cuentas.Commands;
using Kash.Application.Features.Gastos.Commands;
using Kash.Application.Features.Ingresos.Commands;
using Kash.Application.Features.Movimientos.Commands.Deshacer;
using Kash.Application.Features.Papelera;
using Kash.Application.Features.Traspasos.Commands;
using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using Kash.Infrastructure.Services;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Services;
using SergioIzq.Domain.Kernel.Abstractions.Enums;
using SergioIzq.Domain.Kernel.Interfaces;
using SergioIzq.Infrastructure.Kernel.DependencyInjection;
using SergioIzq.Infrastructure.Kernel.Persistence;
using Xunit;

namespace Kash.Tests;

/// <summary>
/// Borrado lógico + restauración + purga con el flujo real: handler de borrado del kernel, UnitOfWork,
/// eventos de saldo, RestaurarMovimientoCommandHandler y PapeleraService, sobre SQLite en memoria.
/// Las consultas Dapper (listado, /periodo, /resumen...) son SQL de MySQL y no se ejecutan aquí.
/// </summary>
public sealed class PapeleraTests : IAsyncLifetime
{
    private static readonly Guid Usuario = Guid.NewGuid();

    // Sin FKs: así no hace falta sembrar conceptos, formas de pago, usuarios...
    private readonly SqliteConnection _conexion = new("Data Source=:memory:;Foreign Keys=False");
    private readonly FicherosFalsos _ficheros = new();
    private ServiceProvider _sp = null!;

    public async Task InitializeAsync()
    {
        await _conexion.OpenAsync();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()); // ventana por defecto: 30 días
        services.AddDbContext<KashDbContext>(o => o.UseSqlite(_conexion));
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<KashDbContext>());
        services.AddKernelUnitOfWork();
        services.AddKernelRepositories(typeof(PapeleraService).Assembly);
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(
            typeof(RestaurarMovimientoCommand).Assembly, typeof(PapeleraService).Assembly));
        services.AddDistributedMemoryCache();
        services.AddKernelCache();
        services.AddScoped<IUserContext>(_ => new UsuarioFijo(Usuario));
        services.AddSingleton<IFileStorageService>(_ficheros);
        services.AddScoped<IPapeleraService, PapeleraService>();
        services.AddSingleton<IDbConnectionFactory, SinDapper>(); // los repos de lectura se inyectan pero aquí no se usan
        _sp =services.BuildServiceProvider();

        await using var scope = _sp.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<KashDbContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _sp.DisposeAsync();
        await _conexion.DisposeAsync();
    }

    [Fact]
    public async Task Eliminar_gasto_lo_saca_de_las_consultas_y_del_saldo()
    {
        var cuenta = await CrearCuenta(100);
        var gasto = await CrearGasto(cuenta, 25);
        Assert.Equal(75, await Saldo(cuenta));

        var resultado = await Enviar(new DeleteGastoCommand(gasto));

        Assert.True(resultado.IsSuccess);
        Assert.Equal(100, await Saldo(cuenta));
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        Assert.False(await db.Set<Gasto>().AnyAsync());
        var fila = await db.Set<Gasto>().IgnoreQueryFilters().SingleAsync();
        Assert.NotNull(fila.DeletedAt); // la fila sigue ahí, marcada
    }

    [Fact]
    public async Task Eliminar_un_gasto_de_otro_usuario_da_404_y_no_lo_toca()
    {
        var cuenta = await CrearCuenta(100);
        var ajeno = await CrearGasto(cuenta, 25, usuario: Guid.NewGuid());

        var resultado = await Enviar(new DeleteGastoCommand(ajeno)); // IUserContext = Usuario

        Assert.Equal(ErrorType.NotFound, resultado.Error.Type);
        Assert.Equal(75, await Saldo(cuenta));
        await using var scope = _sp.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<KashDbContext>().Set<Gasto>().AnyAsync());
    }

    [Fact]
    public async Task Restaurar_gasto_vuelve_con_el_mismo_id_sus_extras_y_el_saldo()
    {
        var cuenta = await CrearCuenta(100);
        var gasto = await CrearGasto(cuenta, 25);
        await CrearExtra(gasto, "ticket-1.jpg");
        await Enviar(new DeleteGastoCommand(gasto));

        var resultado = await Restaurar(TipoMovimiento.Gasto, gasto);

        Assert.True(resultado.IsSuccess);
        Assert.Equal(gasto, resultado.Value);
        Assert.Equal(75, await Saldo(cuenta));
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var restaurado = await db.Set<Gasto>().SingleAsync();
        Assert.Equal(gasto, restaurado.Id.Value);
        var extra = await db.MovimientosExtra.SingleAsync();
        Assert.Equal(("viaje,cena", "ticket-1.jpg", 10m), (extra.Etiquetas, extra.AdjuntoUrl, extra.ImportePersona));
    }

    [Fact]
    public async Task Traspaso_eliminado_y_restaurado_deja_las_dos_cuentas_como_estaban()
    {
        var origen = await CrearCuenta(100);
        var destino = await CrearCuenta(50);
        var traspaso = await Guardar(Traspaso.Create(origen, destino, Cantidad.CreateFromDatabase(30), Hoy(), UsuarioId.CreateFromDatabase(Usuario), null));
        Assert.Equal((70, 80), (await Saldo(origen), await Saldo(destino)));

        await Enviar(new DeleteTraspasoCommand(traspaso.Id.Value));
        Assert.Equal((100, 50), (await Saldo(origen), await Saldo(destino)));

        var resultado = await Restaurar(TipoMovimiento.Traspaso, traspaso.Id.Value);
        Assert.True(resultado.IsSuccess);
        Assert.Equal((70, 80), (await Saldo(origen), await Saldo(destino)));
    }

    [Fact]
    public async Task Restaurar_un_movimiento_de_otro_usuario_da_404()
    {
        var gasto = await CrearGasto(await CrearCuenta(100), 25);
        await Enviar(new DeleteGastoCommand(gasto));

        var resultado = await Enviar(new RestaurarMovimientoCommand(TipoMovimiento.Gasto, gasto) { UsuarioId = Guid.NewGuid() });

        Assert.Equal(ErrorType.NotFound, resultado.Error.Type);
    }

    [Fact]
    public async Task Restaurar_un_movimiento_no_eliminado_da_404()
    {
        var gasto = await CrearGasto(await CrearCuenta(100), 25);

        var resultado = await Restaurar(TipoMovimiento.Gasto, gasto);

        Assert.Equal(ErrorType.NotFound, resultado.Error.Type);
    }

    [Fact]
    public async Task Restaurar_fuera_de_la_ventana_da_409()
    {
        var cuenta = await CrearCuenta(100);
        var gasto = await CrearGasto(cuenta, 25);
        await Enviar(new DeleteGastoCommand(gasto));
        await FijarDeletedAt(gasto, DateTime.UtcNow.AddDays(-31));

        var resultado = await Restaurar(TipoMovimiento.Gasto, gasto);

        Assert.Equal(ErrorType.Conflict, resultado.Error.Type);
        Assert.Equal("Movimiento.RestauracionNoPosible", resultado.Error.Code);
        Assert.Equal(100, await Saldo(cuenta)); // no se ha reaplicado
    }

    [Fact]
    public async Task La_purga_borra_solo_lo_que_esta_fuera_de_la_ventana()
    {
        var cuenta = await CrearCuenta(1000);
        var antiguo = await CrearGasto(cuenta, 10);
        var reciente = await CrearGasto(cuenta, 20);
        var activo = await CrearGasto(cuenta, 30);
        await CrearExtra(antiguo, "ticket-antiguo.jpg");
        await CrearExtra(reciente, "ticket-reciente.jpg");
        await Enviar(new DeleteGastoCommand(antiguo));
        await Enviar(new DeleteGastoCommand(reciente));
        await FijarDeletedAt(antiguo, DateTime.UtcNow.AddDays(-31));

        await using var scope = _sp.CreateAsyncScope();
        var purgados = await scope.ServiceProvider.GetRequiredService<IPapeleraService>().PurgarAsync();

        Assert.Equal(1, purgados);
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var quedan = await db.Set<Gasto>().IgnoreQueryFilters().Select(g => g.Id).ToListAsync();
        Assert.Equal(new[] { activo, reciente }.Order(), quedan.Select(id => id.Value).Order());
        Assert.Equal(reciente, (await db.MovimientosExtra.SingleAsync()).MovimientoId);
        Assert.Equal(["ticket-antiguo.jpg"], _ficheros.Borrados);
    }

    [Theory]
    [InlineData(false, 100)] // importación normal: deshacer devuelve el saldo previo
    [InlineData(true, 75)]   // el saldo ya incluía lo importado: deshacer no lo mueve
    public async Task Deshacer_importacion_respeta_si_el_saldo_ya_incluia_los_movimientos(bool saldoYaIncluido, decimal esperado)
    {
        var cuenta = await CrearCuenta(100);
        var gasto = await CrearGasto(cuenta, 25);
        var ajeno = await CrearGasto(cuenta, 5, usuario: Guid.NewGuid());

        var r = await Enviar(new DeshacerImportacionCommand([gasto, ajeno], [], saldoYaIncluido));

        Assert.Equal((1, 1), (r.Value.Borrados, r.Value.Fallidos));
        Assert.Equal(esperado - 5, await Saldo(cuenta));
    }

    // ---------- Eliminar una cuenta ----------

    [Theory]
    [InlineData("gasto", "Cuenta.ConMovimientos")]
    [InlineData("ingreso", "Cuenta.ConMovimientos")]
    [InlineData("traspaso enviado", "Cuenta.ConMovimientos")]
    [InlineData("traspaso recibido", "Cuenta.ConMovimientos")]
    [InlineData("gasto programado inactivo", "Cuenta.ConProgramados")]
    [InlineData("ingreso programado", "Cuenta.ConProgramados")]
    [InlineData("traspaso programado enviado", "Cuenta.ConProgramados")]
    [InlineData("traspaso programado recibido", "Cuenta.ConProgramados")]
    [InlineData("banco", "Cuenta.VinculadaAlBanco")]
    public async Task Una_cuenta_en_uso_da_409_y_conserva_todo_incluida_la_papelera(string uso, string codigo)
    {
        var cuenta = await CrearCuenta(100);
        var otra = await CrearCuenta(100);
        var enPapelera = await CrearGasto(cuenta, 5);
        await CrearExtra(enPapelera, "ticket.jpg");
        await Enviar(new DeleteGastoCommand(enPapelera));
        await Insertar(Uso(uso, cuenta, otra));
        var antes = await Filas();

        var resultado = await Enviar(new DeleteCuentaCommand(cuenta.Value));

        Assert.Equal((ErrorType.Conflict, codigo), (resultado.Error.Type, resultado.Error.Code));
        Assert.Equal(antes, await Filas());
        Assert.Empty(_ficheros.Borrados);
    }

    [Fact]
    public async Task Eliminar_una_cuenta_se_lleva_su_papelera_y_conserva_la_de_otras()
    {
        var cuenta = await CrearCuenta(100);
        var otra = await CrearCuenta(100);
        var gasto = await CrearGasto(cuenta, 10);
        var ingreso = (Ingreso)Uso("ingreso", cuenta, otra);
        var enviado = (Traspaso)Uso("traspaso enviado", cuenta, otra);
        var recibido = (Traspaso)Uso("traspaso recibido", cuenta, otra);
        await Guardar(ingreso);
        await Guardar(enviado);
        await Guardar(recibido);
        var gastoDeOtra = await CrearGasto(otra, 20);
        await CrearExtra(gasto, "ticket-propio.jpg");
        await CrearExtra(gastoDeOtra, "ticket-otra.jpg");
        await Insertar(new BancaVerificadoRecord { MovimientoKashId = gasto, UsuarioId = Usuario, Fecha = DateTime.UtcNow });
        await Insertar(new BancaVerificadoRecord { MovimientoKashId = gastoDeOtra, UsuarioId = Usuario, Fecha = DateTime.UtcNow });
        await Insertar(new ObjetivoAhorroRecord { Id = Guid.NewGuid(), UsuarioId = Usuario, Nombre = "Viaje", ImporteObjetivo = 500, CuentaId = cuenta.Value });
        await Enviar(new DeleteGastoCommand(gasto));
        await Enviar(new DeleteIngresoCommand(ingreso.Id.Value));
        await Enviar(new DeleteTraspasoCommand(enviado.Id.Value));
        await Enviar(new DeleteTraspasoCommand(recibido.Id.Value));
        await Enviar(new DeleteGastoCommand(gastoDeOtra));

        var resultado = await Enviar(new DeleteCuentaCommand(cuenta.Value));

        Assert.True(resultado.IsSuccess);
        await using (var scope = _sp.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
            Assert.Equal(otra, (await db.Set<Cuenta>().SingleAsync()).Id);
            Assert.Equal(gastoDeOtra, (await db.Set<Gasto>().IgnoreQueryFilters().SingleAsync()).Id.Value);
            Assert.False(await db.Set<Ingreso>().IgnoreQueryFilters().AnyAsync());
            Assert.False(await db.Set<Traspaso>().IgnoreQueryFilters().AnyAsync());
            Assert.Equal(gastoDeOtra, (await db.MovimientosExtra.SingleAsync()).MovimientoId);
            Assert.Equal(gastoDeOtra, (await db.BancaVerificados.SingleAsync()).MovimientoKashId);
            Assert.Equal("Viaje", (await db.ObjetivosAhorro.SingleAsync()).Nombre);
        }
        Assert.Equal(["ticket-propio.jpg"], _ficheros.Borrados);
        Assert.Equal(ErrorType.NotFound, (await Restaurar(TipoMovimiento.Gasto, gasto)).Error.Type);
        Assert.True((await Restaurar(TipoMovimiento.Gasto, gastoDeOtra)).IsSuccess);
    }

    // ---------- Helpers ----------

    /// <summary>Algo que usa la cuenta, sin guardar.</summary>
    private static object Uso(string uso, CuentaId cuenta, CuentaId otra)
    {
        var usuario = UsuarioId.CreateFromDatabase(Usuario);
        var importe = Cantidad.CreateFromDatabase(10);
        var concepto = ConceptoId.CreateFromDatabase(Guid.NewGuid());
        var formaPago = FormaPagoId.CreateFromDatabase(Guid.NewGuid());
        var mensual = Frecuencia.Create("MENSUAL").Value;
        var fecha = DateTime.Today.AddDays(3);
        switch (uso)
        {
            case "gasto": return Gasto.Create(importe, Hoy(), concepto, null, null, cuenta, formaPago, usuario, null);
            case "ingreso": return Ingreso.Create(importe, Hoy(), concepto, null, null, cuenta, formaPago, usuario, null);
            case "traspaso enviado": return Traspaso.Create(cuenta, otra, importe, Hoy(), usuario, null);
            case "traspaso recibido": return Traspaso.Create(otra, cuenta, importe, Hoy(), usuario, null);
            case "gasto programado inactivo":
                var programado = GastoProgramado.Create(importe, fecha, concepto, null, mensual, null, cuenta, formaPago, usuario, "job");
                programado.Desactivar();
                return programado;
            case "ingreso programado": return IngresoProgramado.Create(importe, fecha, concepto, null, mensual, null, cuenta, formaPago, "job", usuario);
            case "traspaso programado enviado": return TraspasoProgramado.Create(cuenta, otra, importe, fecha, mensual, usuario, "job").Value;
            case "traspaso programado recibido": return TraspasoProgramado.Create(otra, cuenta, importe, fecha, mensual, usuario, "job").Value;
            case "banco": return new BancaCuentaRecord { Id = Guid.NewGuid(), ConexionId = Guid.NewGuid(), UsuarioId = Usuario, AccountUid = "uid", CuentaKashId = cuenta.Value };
            default: throw new ArgumentOutOfRangeException(nameof(uso));
        }
    }

    /// <summary>Directo por el contexto, sin eventos de dominio (los de los programados necesitan Hangfire).</summary>
    private async Task Insertar(object fila)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        db.Add(fila);
        await db.SaveChangesAsync();
    }

    private async Task<string> Filas()
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        return string.Join(',',
            await db.Set<Cuenta>().CountAsync(),
            await db.Set<Gasto>().IgnoreQueryFilters().CountAsync(),
            await db.Set<Ingreso>().CountAsync(),
            await db.Set<Traspaso>().CountAsync(),
            await db.Set<GastoProgramado>().CountAsync(),
            await db.Set<IngresoProgramado>().CountAsync(),
            await db.Set<TraspasoProgramado>().CountAsync(),
            await db.BancaCuentas.CountAsync(),
            await db.MovimientosExtra.CountAsync());
    }

    private async Task<TResponse> Enviar<TResponse>(IRequest<TResponse> request)
    {
        await using var scope = _sp.CreateAsyncScope(); // un scope por petición, como en la API
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private Task<SergioIzq.Domain.Kernel.Abstractions.Results.Result<Guid>> Restaurar(TipoMovimiento tipo, Guid id)
        => Enviar(new RestaurarMovimientoCommand(tipo, id) { UsuarioId = Usuario });

    private static FechaRegistro Hoy() => FechaRegistro.CreateFromDatabase(DateTime.Today);

    private async Task<CuentaId> CrearCuenta(decimal saldo)
    {
        var cuenta = Cuenta.Create(Nombre.CreateFromDatabase("Cuenta"), Cantidad.CreateFromDatabase(saldo), UsuarioId.CreateFromDatabase(Usuario));
        return (await Guardar(cuenta)).Id;
    }

    private async Task<Guid> CrearGasto(CuentaId cuenta, decimal importe, Guid? usuario = null)
    {
        var gasto = Gasto.Create(Cantidad.CreateFromDatabase(importe), Hoy(), ConceptoId.CreateFromDatabase(Guid.NewGuid()), null, null,
            cuenta, FormaPagoId.CreateFromDatabase(Guid.NewGuid()), UsuarioId.CreateFromDatabase(usuario ?? Usuario), null);
        return (await Guardar(gasto)).Id.Value;
    }

    /// <summary>Alta por el UnitOfWork, para que el evento de creación aplique el saldo como en la API.</summary>
    private async Task<T> Guardar<T>(T entidad) where T : class
    {
        await using var scope = _sp.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<KashDbContext>().Add(entidad);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return entidad;
    }

    private async Task CrearExtra(Guid gasto, string adjunto)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        db.MovimientosExtra.Add(new MovimientoExtraRecord
        {
            MovimientoId = gasto, Tipo = "gasto", UsuarioId = Usuario, Etiquetas = "viaje,cena",
            AdjuntoUrl = adjunto, PersonaId = Guid.NewGuid(), ImportePersona = 10m, FechaActualizacion = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task FijarDeletedAt(Guid gasto, DateTime fecha)
    {
        await using var scope = _sp.CreateAsyncScope();
        var id = GastoId.CreateFromDatabase(gasto);
        await scope.ServiceProvider.GetRequiredService<KashDbContext>().Set<Gasto>().IgnoreQueryFilters()
            .Where(g => g.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.DeletedAt, fecha));
    }

    private async Task<decimal> Saldo(CuentaId cuenta)
    {
        await using var scope = _sp.CreateAsyncScope();
        var c = await scope.ServiceProvider.GetRequiredService<KashDbContext>().Set<Cuenta>().AsNoTracking().SingleAsync(x => x.Id == cuenta);
        return c.Saldo.Valor;
    }

    private sealed class UsuarioFijo(Guid id) : IUserContext
    {
        public Guid? UserId => id;
    }

    private sealed class SinDapper : IDbConnectionFactory
    {
        public System.Data.IDbConnection CreateConnection() => throw new NotSupportedException("Las consultas Dapper son SQL de MySQL.");
    }

    private sealed class FicherosFalsos : IFileStorageService
    {
        public List<string> Borrados { get; } = [];

        public Task<string> SaveFileAsync(Stream fileStream, string fileName, string contentType, string containerName)
            => Task.FromResult(fileName);

        public Task DeleteFileAsync(string? fileRoute, string containerName)
        {
            Borrados.Add(fileRoute!);
            return Task.CompletedTask;
        }
    }
}
