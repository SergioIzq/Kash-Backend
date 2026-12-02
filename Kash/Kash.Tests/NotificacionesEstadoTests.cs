using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using Kash.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kash.Tests;

/// <summary>Avisos de la campana leídos y descartados, compartidos entre dispositivos.</summary>
public sealed class NotificacionesEstadoTests : IAsyncLifetime
{
    private static readonly Guid Usuario = Guid.NewGuid();
    private static readonly Guid Otro = Guid.NewGuid();

    private readonly SqliteConnection _conexion = new("Data Source=:memory:;Foreign Keys=False");
    private KashDbContext _db = null!;
    private NotificacionesEstadoService _servicio = null!;

    public async Task InitializeAsync()
    {
        await _conexion.OpenAsync();
        _db = new KashDbContext(new DbContextOptionsBuilder<KashDbContext>().UseSqlite(_conexion)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).Options);
        await _db.Database.EnsureCreatedAsync();
        _servicio = new NotificacionesEstadoService(_db);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _conexion.DisposeAsync();
    }

    [Fact]
    public async Task Leer_y_descartar_se_guardan_por_usuario()
    {
        await _servicio.MarcarAsync(Usuario, ["pres:ocio:2026-12:80", "banco:2026-12-02:3"], descartar: false);
        await _servicio.MarcarAsync(Usuario, ["banco:2026-12-02:3", "resumen:2026-11"], descartar: true);

        var estado = await _servicio.GetAsync(Usuario);
        Assert.Equal(["banco:2026-12-02:3", "pres:ocio:2026-12:80", "resumen:2026-11"], estado.Leidas.Order());
        Assert.Equal(["banco:2026-12-02:3", "resumen:2026-11"], estado.Descartadas.Order());

        var otro = await _servicio.GetAsync(Otro);
        Assert.Empty(otro.Leidas);
        Assert.Empty(otro.Descartadas);
    }

    [Fact]
    public async Task Marcar_como_leida_no_quita_un_descarte_y_repetir_no_duplica()
    {
        await _servicio.MarcarAsync(Usuario, ["saldo:cuenta:2026-12-20"], descartar: true);
        await _servicio.MarcarAsync(Usuario, ["saldo:cuenta:2026-12-20", "saldo:cuenta:2026-12-20"], descartar: false);

        var estado = await _servicio.GetAsync(Usuario);
        Assert.Equal(["saldo:cuenta:2026-12-20"], estado.Descartadas);
        Assert.Equal(1, await _db.NotificacionesEstado.CountAsync());
    }

    [Fact]
    public async Task Claves_vacias_o_demasiado_largas_se_ignoran()
    {
        await _servicio.MarcarAsync(Usuario, ["", "  ", new string('x', NotificacionesEstadoService.MaxLongitudClave + 1), "ok"], descartar: false);

        Assert.Equal(["ok"], (await _servicio.GetAsync(Usuario)).Leidas);
    }

    [Fact]
    public async Task Lo_que_lleva_mas_de_120_dias_sin_tocarse_se_borra()
    {
        _db.NotificacionesEstado.Add(new NotificacionEstadoRecord
        {
            UsuarioId = Usuario, Clave = "resumen:2026-01", Leida = true, Descartada = true, FechaActualizacion = DateTime.UtcNow.AddDays(-121)
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        await _servicio.MarcarAsync(Usuario, ["resumen:2026-11"], descartar: true);

        var estado = await _servicio.GetAsync(Usuario);
        Assert.Equal(["resumen:2026-11"], estado.Descartadas);
    }
}
