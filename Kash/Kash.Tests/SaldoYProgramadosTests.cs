using System.Reflection;
using Kash.Application.Features.GastosProgramados.Commands.Execute;
using Kash.Application.Interfaces;
using Hangfire;
using Kash.Domain;
using Kash.Domain.TraspasosProgramados.Eventos;
using Kash.Infrastructure.EventHandlers;
using Kash.Infrastructure.Persistence;
using Kash.Infrastructure.Persistence.Command;
using Kash.Shared.Application.Dtos;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SergioIzq.Application.Kernel.Services;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using SergioIzq.Infrastructure.Kernel.DependencyInjection;
using Xunit;

namespace Kash.Tests;

/// <summary>
/// Saldo: dos guardados a la vez sobre la misma cuenta no se pisan (token de concurrencia).
/// Programados: si no se puede crear el movimiento, Hangfire debe ver una excepción para reintentar;
/// si ya se creó y solo falla el aviso, no (reintentar lo duplicaría).
/// </summary>
public sealed class SaldoYProgramadosTests : IAsyncLifetime
{
    private static readonly Guid Usuario = Guid.NewGuid();
    private readonly SqliteConnection _conexion = new("Data Source=:memory:;Foreign Keys=False");
    private ServiceProvider _sp = null!;
    private readonly CacheGrabada _cache = new();

    public async Task InitializeAsync()
    {
        await _conexion.OpenAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ICacheService>(_cache);
        services.AddScoped<CacheInvalidationInterceptor>();
        services.AddDbContext<KashDbContext>((sp, o) => o.UseSqlite(_conexion).AddInterceptors(sp.GetRequiredService<CacheInvalidationInterceptor>()));
        services.AddSingleton(Falso<SergioIzq.Infrastructure.Kernel.Persistence.IDbConnectionFactory>.Con(_ => throw new NotSupportedException("Las consultas Dapper son SQL de MySQL.")));
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<KashDbContext>());
        services.AddKernelUnitOfWork();
        services.AddKernelRepositories(typeof(KashDbContext).Assembly);
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(KashDbContext).Assembly));
        _sp = services.BuildServiceProvider();
        await using var scope = _sp.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<KashDbContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _sp.DisposeAsync();
        await _conexion.DisposeAsync();
    }

    [Fact]
    public async Task Dos_guardados_a_la_vez_sobre_el_saldo_no_se_pisan()
    {
        var cuenta = Cuenta.Create(Nombre.CreateFromDatabase("Cuenta"), Cantidad.CreateFromDatabase(100), UsuarioId.CreateFromDatabase(Usuario));
        await Guardar(cuenta);

        // A lee la cuenta (100) y le resta 10 en memoria...
        await using var scopeA = _sp.CreateAsyncScope();
        var dbA = scopeA.ServiceProvider.GetRequiredService<KashDbContext>();
        var cuentaA = (await dbA.Set<Cuenta>().FindAsync(cuenta.Id))!;
        cuentaA.Retirar(Cantidad.CreateFromDatabase(10));

        // ...mientras tanto se registra un gasto de 25 en la misma cuenta (el evento deja el saldo en 75)...
        await Guardar(Gasto.Create(Cantidad.CreateFromDatabase(25), FechaRegistro.CreateFromDatabase(DateTime.Today),
            ConceptoId.CreateFromDatabase(Guid.NewGuid()), null, null, cuenta.Id, FormaPagoId.CreateFromDatabase(Guid.NewGuid()),
            UsuarioId.CreateFromDatabase(Usuario), null));

        // ...y A guarda: antes escribía 90 y el gasto desaparecía del saldo; ahora falla y el saldo sigue bien.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => dbA.SaveChangesAsync());
        await using var scope = _sp.CreateAsyncScope();
        var saldo = (await scope.ServiceProvider.GetRequiredService<KashDbContext>().Set<Cuenta>().AsNoTracking().SingleAsync()).Saldo.Valor;
        Assert.Equal(75, saldo);
    }

    [Fact]
    public async Task Crear_un_gasto_invalida_la_cache_de_la_cuenta_cuyo_saldo_cambia()
    {
        var cuenta = Cuenta.Create(Nombre.CreateFromDatabase("Cuenta"), Cantidad.CreateFromDatabase(100), UsuarioId.CreateFromDatabase(Usuario));
        await Guardar(cuenta);
        _cache.Quitadas.Clear();

        await Guardar(Gasto.Create(Cantidad.CreateFromDatabase(25), FechaRegistro.CreateFromDatabase(DateTime.Today),
            ConceptoId.CreateFromDatabase(Guid.NewGuid()), null, null, cuenta.Id, FormaPagoId.CreateFromDatabase(Guid.NewGuid()),
            UsuarioId.CreateFromDatabase(Usuario), null));

        // El saldo lo cambia un event handler, fuera de los handlers CRUD del kernel que invalidaban.
        Assert.Contains($"list_version:Cuenta:{Usuario}", _cache.Quitadas);
        Assert.Contains($"Cuenta:{cuenta.Id.Value}", _cache.Quitadas);
        Assert.Contains($"list_version:Gasto:{Usuario}", _cache.Quitadas);
    }

    private sealed class CacheGrabada : ICacheService
    {
        public List<string> Quitadas { get; } = [];
        public Task<T?> GetAsync<T>(string key) => Task.FromResult(default(T));
        public Task SetAsync<T>(string key, T value, TimeSpan? slidingExpiration = null, TimeSpan? absoluteExpiration = null) => Task.CompletedTask;
        public Task RemoveAsync(string key) { Quitadas.Add(key); return Task.CompletedTask; }
        public Task<bool> ExistsAsync(string key) => Task.FromResult(false);
        public Task InvalidateByPatternAsync(string pattern) => Task.CompletedTask;
    }

    [Fact]
    public async Task Programado_que_no_puede_crear_el_gasto_lanza_para_que_Hangfire_reintente()
    {
        var handler = Handler(Result.Failure<Guid>(Error.Failure("Error.Unexpected", "Error", "conflicto")), pushFalla: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(new ExecuteGastoProgramadoCommand(Guid.NewGuid()), default));
    }

    [Fact]
    public async Task Programado_ya_creado_no_lanza_aunque_falle_el_aviso()
    {
        var handler = Handler(Result.Success(Guid.NewGuid()), pushFalla: true);

        var resultado = await handler.Handle(new ExecuteGastoProgramadoCommand(Guid.NewGuid()), default);

        Assert.True(resultado.IsSuccess);
    }

    [Fact]
    public async Task Traspaso_programado_editado_reprograma_su_job_y_al_desactivarlo_o_borrarlo_se_quita()
    {
        var jobs = new JobsGrabados();
        var programador = new TraspasoProgramadoCreadoEventHandler(jobs, NullLogger<TraspasoProgramadoCreadoEventHandler>.Instance);
        var borrador = new TraspasoProgramadoEliminadoEventHandler(jobs, NullLogger<TraspasoProgramadoEliminadoEventHandler>.Instance);
        var mensual = Frecuencia.Create("Mensual").Value;
        var traspaso = TraspasoProgramado.Create(CuentaId.CreateFromDatabase(Guid.NewGuid()), CuentaId.CreateFromDatabase(Guid.NewGuid()),
            Cantidad.CreateFromDatabase(100), DateTime.Today.AddDays(1), mensual, UsuarioId.CreateFromDatabase(Usuario), "otro-job-id").Value;
        var id = traspaso.Id.Value.ToString();

        foreach (var activo in new[] { true, false })
        {
            traspaso.Update(traspaso.CuentaOrigenId, traspaso.CuentaDestinoId, traspaso.Importe, traspaso.FechaEjecucion, mensual, activo);
            await programador.Handle(traspaso.DomainEvents.OfType<TraspasoProgramadoReprogramadoEvent>().Last(), default);
        }
        traspaso.MarkAsDeleted();
        await borrador.Handle(traspaso.DomainEvents.OfType<TraspasoProgramadoEliminadoEvent>().Single(), default);

        // Siempre con la clave con la que se programó (el Id), nunca con HangfireJobId.
        Assert.Equal([$"AddOrUpdate {id}", $"RemoveIfExists {id}", $"RemoveIfExists {id}"], jobs.Llamadas);
    }

    private sealed class JobsGrabados : IRecurringJobManager
    {
        public List<string> Llamadas { get; } = [];
        public void AddOrUpdate(string recurringJobId, Hangfire.Common.Job job, string cronExpression, RecurringJobOptions options) => Llamadas.Add($"AddOrUpdate {recurringJobId}");
        public void Trigger(string recurringJobId) { }
        public void RemoveIfExists(string recurringJobId) => Llamadas.Add($"RemoveIfExists {recurringJobId}");
    }

    private async Task Guardar<T>(T entidad) where T : class
    {
        await using var scope = _sp.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<KashDbContext>().Add(entidad);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static ExecuteGastoProgramadoCommandHandler Handler(Result<Guid> alCrear, bool pushFalla)
    {
        var programado = new GastoProgramadoDto { Id = Guid.NewGuid(), Activo = true, Importe = 40, UsuarioId = Usuario };
        return new ExecuteGastoProgramadoCommandHandler(
            Falso<IReadRepository<GastoProgramado, GastoProgramadoDto, GastoProgramadoId>>.Con(_ => programado),
            Falso<IReadRepository<Usuario, UsuarioDto, UsuarioId>>.Con(_ => null),
            Falso<IMediator>.Con(_ => alCrear),
            // Cuenta sin banco: se crea como siempre.
            Falso<IOcurrenciasProgramadoService>.Con(m => m.Name == nameof(IOcurrenciasProgramadoService.DecidirEjecucionAsync)
                ? new EjecucionProgramado(DecisionEjecucion.Crear, DateTime.Today, false) : null),
            Falso<IEmailService>.Con(_ => null),
            Falso<IPushService>.Con(_ => pushFalla ? throw new HttpRequestException("push caído") : 1),
            NullLogger<ExecuteGastoProgramadoCommandHandler>.Instance);
    }

    /// <summary>Implementación de cualquier interfaz: cada método devuelve lo que diga la función (envuelto en Task si toca).</summary>
    public class Falso<T> : DispatchProxy where T : class
    {
        private Func<MethodInfo, object?> _responder = null!;

        public static T Con(Func<MethodInfo, object?> responder)
        {
            var falso = Create<T, Falso<T>>();
            ((Falso<T>)(object)falso)._responder = responder;
            return falso;
        }

        protected override object? Invoke(MethodInfo? metodo, object?[]? args)
        {
            var tipo = metodo!.ReturnType;
            if (tipo == typeof(Task)) { _responder(metodo); return Task.CompletedTask; }
            var valor = _responder(metodo);
            return tipo.IsGenericType && tipo.GetGenericTypeDefinition() == typeof(Task<>)
                ? typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(tipo.GetGenericArguments()[0]).Invoke(null, [valor])
                : valor;
        }
    }
}
