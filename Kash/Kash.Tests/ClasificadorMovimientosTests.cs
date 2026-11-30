using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Services;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kash.Tests;

/// <summary>Categorización de líneas de extracto sin regla: historial, proveedores y comercios habituales.</summary>
public sealed class ClasificadorMovimientosTests : IAsyncLifetime
{
    private static readonly Guid Usuario = Guid.NewGuid();
    private static readonly UsuarioId U = UsuarioId.CreateFromDatabase(Usuario);

    private readonly SqliteConnection _conexion = new("Data Source=:memory:;Foreign Keys=False");
    private KashDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _conexion.OpenAsync();
        _db = new KashDbContext(new DbContextOptionsBuilder<KashDbContext>().UseSqlite(_conexion).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _conexion.DisposeAsync();
    }

    [Fact]
    public async Task Mismo_texto_que_un_movimiento_anterior_usa_su_concepto_aunque_cambien_tarjeta_y_fecha()
    {
        var canas = Concepto("Cañas", Categoria("Ocio"));
        await Gasto(canas, "COMPRA TARJ. 5402XXXX1234 BAR PEPE 12/03");

        var s = await Clasificar("COMPRA TARJ. 5402XXXX9999 BAR PEPE 15/04");

        // Gana al comercio habitual "BAR" → Restaurantes: es lo que eligió el usuario.
        Assert.Equal(("Ocio", "Cañas", "historial"), (s!.CategoriaNombre, s.ConceptoNombre, s.Origen));
    }

    [Fact]
    public async Task Proveedor_del_usuario_en_el_texto_usa_su_concepto_habitual()
    {
        var supermercado = Concepto("Supermercado", Categoria("Alimentación"));
        var mercadona = Proveedor.Create(Nombre.CreateFromDatabase("Mercadona"), U);
        _db.Add(mercadona);
        await Gasto(supermercado, "Compra semanal", mercadona.Id);

        var s = await Clasificar("COMPRA TARJETA MERCADONA VALENCIA 28/11");

        Assert.Equal(("Alimentación", "Supermercado", "Mercadona", "proveedor"), (s!.CategoriaNombre, s.ConceptoNombre, s.ProveedorNombre, s.Origen));
    }

    [Fact]
    public async Task Comercio_habitual_con_un_concepto_que_ya_tiene_el_usuario()
    {
        Concepto("Gasolina", Categoria("Transporte"));
        await _db.SaveChangesAsync();

        var s = await Clasificar("COMPRA TARJ. REPSOL E.S. 1234 MADRID");

        Assert.Equal(("Transporte", "Gasolina", "comercio"), (s!.CategoriaNombre, s.ConceptoNombre, s.Origen));
    }

    [Fact]
    public async Task Comercio_habitual_con_solo_la_categoria_usa_el_concepto_por_defecto()
    {
        Categoria("Suscripciones");
        await _db.SaveChangesAsync();

        var s = await Clasificar("NETFLIX.COM 866-579-7172");

        Assert.Equal(("Suscripciones", "Importado del banco"), (s!.CategoriaNombre, s.ConceptoNombre));
    }

    [Fact]
    public async Task Comercio_habitual_sin_categoria_del_usuario_no_inventa_nada()
    {
        Categoria("Ocio");
        await _db.SaveChangesAsync();

        Assert.Null(await Clasificar("COMPRA TARJ. MERCADONA"));
    }

    [Fact]
    public async Task Un_movimiento_anterior_sin_clasificar_no_se_propaga()
    {
        var importado = Concepto("Importado del banco", Categoria("Sin clasificar"));
        await Gasto(importado, "COMPRA TARJ. TIENDA RARA");

        Assert.Null(await Clasificar("COMPRA TARJ. TIENDA RARA"));
    }

    [Fact]
    public async Task Las_palabras_se_comparan_enteras()
    {
        Concepto("Supermercado", Categoria("Alimentación"));
        await _db.SaveChangesAsync();

        Assert.Null(await Clasificar("COMPRA MEDIA MARKT")); // "DIA" no está dentro de "MEDIA"
        Assert.Equal("Supermercado", (await Clasificar("COMPRA DIA %0045"))!.ConceptoNombre);
    }

    [Fact]
    public async Task Nomina_en_un_ingreso()
    {
        Concepto("Nómina", Categoria("Trabajo"));
        await _db.SaveChangesAsync();

        var s = await Clasificar("TRANSFERENCIA NOMINA EMPRESA SL", esGasto: false);

        Assert.Equal(("Trabajo", "Nómina"), (s!.CategoriaNombre, s.ConceptoNombre));
        Assert.Null(await Clasificar("TRANSFERENCIA NOMINA EMPRESA SL", esGasto: true));
    }

    // ---------- Helpers ----------

    private async Task<ClasificacionSugerida?> Clasificar(string descripcion, bool esGasto = true)
    {
        var clasificar = await new ClasificadorMovimientosService(_db)
            .PrepararAsync(Usuario, "Importado del banco", ["Sin clasificar"]);
        return clasificar(descripcion, esGasto);
    }

    private Categoria Categoria(string nombre)
    {
        var c = Domain.Categoria.Create(Nombre.CreateFromDatabase(nombre), U);
        _db.Add(c);
        return c;
    }

    private Concepto Concepto(string nombre, Categoria categoria)
    {
        var c = Domain.Concepto.Create(Nombre.CreateFromDatabase(nombre), categoria.Id, U);
        _db.Add(c);
        return c;
    }

    private async Task Gasto(Concepto concepto, string descripcion, ProveedorId? proveedor = null)
    {
        _db.Add(Domain.Gasto.Create(Cantidad.CreateFromDatabase(10), FechaRegistro.CreateFromDatabase(DateTime.Today),
            concepto.Id, proveedor, null, CuentaId.CreateFromDatabase(Guid.NewGuid()), FormaPagoId.CreateFromDatabase(Guid.NewGuid()),
            U, new Descripcion(descripcion)));
        await _db.SaveChangesAsync();
    }
}
