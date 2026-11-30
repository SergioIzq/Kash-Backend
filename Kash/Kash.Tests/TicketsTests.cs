using System.ClientModel.Primitives;
using System.Security.Claims;
using Azure;
using Azure.AI.DocumentIntelligence;
using Kash.Api.Controllers;
using Kash.Application.Features.Tickets;
using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Services;
using Kash.Shared.Application.Dtos;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Xunit;

namespace Kash.Tests;

/// <summary>
/// POST /api/tickets/leer a través del controlador real, con Azure simulado y los proveedores en SQLite.
/// </summary>
public sealed class TicketsTests : IAsyncLifetime
{
    private static readonly Guid Usuario = Guid.NewGuid();
    private static readonly DateOnly Ayer = DateOnly.FromDateTime(DateTime.Today.AddDays(-1));

    private readonly SqliteConnection _conexion = new("Data Source=:memory:;Foreign Keys=False");
    private ServiceProvider _sp = null!;
    private ILectorTickets _lector = new LectorFalso(new ReciboLeido(23.45m, 0.94, Ayer, "MERCADONA"));

    public async Task InitializeAsync()
    {
        await _conexion.OpenAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<KashDbContext>(o => o.UseSqlite(_conexion));
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<LeerTicketCommand>());
        services.AddScoped<IProveedorCoincidencia, ProveedorCoincidenciaService>();
        services.AddScoped<ITicketSugerencias, TicketSugerenciaService>();
        services.AddScoped(_ => _lector);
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
    public async Task Ticket_con_total_fecha_y_comercio_devuelve_los_tres_campos()
    {
        var (status, ticket) = await Leer();

        Assert.Equal(200, status);
        Assert.Equal(new TicketLeido(23.45m, Ayer, "Mercadona", null, 0.94), ticket);
    }

    [Fact]
    public async Task Ticket_sin_total_devuelve_importe_null_y_200()
    {
        _lector = new LectorFalso(new ReciboLeido(null, null, Ayer, "Mercadona"));

        var (status, ticket) = await Leer();

        Assert.Equal(200, status);
        Assert.Null(ticket!.Importe);
        Assert.Null(ticket.Confianza);
        Assert.Equal(Ayer, ticket.Fecha);
    }

    [Fact]
    public async Task Fecha_futura_devuelve_fecha_null()
    {
        _lector = new LectorFalso(new ReciboLeido(10m, 0.9, DateOnly.FromDateTime(DateTime.Today.AddDays(3)), null));

        var (_, ticket) = await Leer();

        Assert.Null(ticket!.Fecha);
    }

    [Fact]
    public async Task Mercadona_SA_coincide_con_el_proveedor_Mercadona_del_usuario()
    {
        _lector = new LectorFalso(new ReciboLeido(10m, 0.9, Ayer, "MERCADONA, S.A."));
        var mercadona = await CrearProveedor("Mercadona", Usuario);
        await CrearProveedor("Carrefour", Usuario);

        var (_, ticket) = await Leer();

        Assert.Equal(mercadona, ticket!.ProveedorId);
        Assert.Equal("Mercadona, S.A.", ticket.ProveedorNombre);
    }

    [Fact]
    public async Task Proveedor_con_el_mismo_nombre_de_otro_usuario_no_coincide()
    {
        await CrearProveedor("Mercadona", Guid.NewGuid());

        var (_, ticket) = await Leer();

        Assert.Null(ticket!.ProveedorId);
        Assert.Equal("Mercadona", ticket.ProveedorNombre);
    }

    [Fact]
    public async Task Dos_candidatos_parciales_no_coinciden()
    {
        await CrearProveedor("Mercadona Valencia", Usuario);
        await CrearProveedor("Mercadona Online", Usuario);

        var (_, ticket) = await Leer();

        Assert.Null(ticket!.ProveedorId);
    }

    [Fact]
    public async Task Un_unico_candidato_parcial_coincide()
    {
        var unico = await CrearProveedor("Mercadona Valencia", Usuario);

        var (_, ticket) = await Leer();

        Assert.Equal(unico, ticket!.ProveedorId);
    }

    [Theory]
    [InlineData(5 * 1024 * 1024, "image/jpeg")]
    [InlineData(1024, "text/plain")]
    public async Task Archivo_demasiado_grande_o_de_otro_tipo_da_400(int bytes, string contentType)
    {
        var (status, error) = await LeerError(bytes, contentType);

        Assert.Equal(400, status);
        Assert.Equal("Ticket.ArchivoNoValido", error.Code);
    }

    [Fact]
    public async Task Azure_responde_429_da_503()
    {
        _lector = new AzureLectorTickets(new ClienteAzureFalso(429), NullLogger<AzureLectorTickets>.Instance);

        var (status, error) = await LeerError(1024, "image/jpeg");

        Assert.Equal(503, status);
        Assert.Equal("Ticket.LecturaNoDisponible", error.Code);
    }

    [Fact]
    public async Task Sin_configuracion_de_Azure_da_503()
    {
        _lector = new AzureLectorTickets(client: null, NullLogger<AzureLectorTickets>.Instance);

        var (status, error) = await LeerError(1024, "application/pdf");

        Assert.Equal(503, status);
        Assert.Equal("Ticket.LecturaNoDisponible", error.Code);
    }

    [Fact]
    public void Respuesta_de_Azure_usa_el_Total_y_no_el_Subtotal()
    {
        const string json = """
        {"apiVersion":"2024-11-30","modelId":"prebuilt-receipt","content":"","pages":[],
         "documents":[{"docType":"receipt.retailMeal","spans":[],"confidence":0.9,"fields":{
           "Subtotal":{"type":"currency","valueCurrency":{"amount":20.0},"confidence":0.9},
           "Total":{"type":"currency","valueCurrency":{"amount":23.45,"currencyCode":"EUR"},"confidence":0.94},
           "TransactionDate":{"type":"date","valueDate":"2026-11-28","confidence":0.9},
           "MerchantName":{"type":"string","valueString":"MERCADONA, S.A.","confidence":0.9}}}]}
        """;
        var resultado = ModelReaderWriter.Read<AnalyzeResult>(BinaryData.FromString(json))!;

        var recibo = AzureLectorTickets.Mapear(resultado);

        Assert.Equal(23.45m, recibo.Total);
        Assert.Equal(0.94, recibo.ConfianzaTotal!.Value, 3);
        Assert.Equal(new DateOnly(2026, 11, 28), recibo.Fecha);
        Assert.Equal("MERCADONA, S.A.", recibo.Comercio);
    }

    [Fact]
    public void Respuesta_de_Azure_sin_documentos_deja_todo_a_null()
    {
        var resultado = ModelReaderWriter.Read<AnalyzeResult>(BinaryData.FromString(
            """{"apiVersion":"2024-11-30","modelId":"prebuilt-receipt","content":"","pages":[],"documents":[]}"""))!;

        Assert.Equal(new ReciboLeido(null, null, null, null, ""), AzureLectorTickets.Mapear(resultado));
    }

    // ---------- Sugerencias: concepto, categoría, forma de pago y cuenta ----------

    [Fact]
    public async Task Proveedor_con_historial_sugiere_lo_habitual()
    {
        var h = await CrearHistorialMercadona();
        _lector = new LectorFalso(new ReciboLeido(10m, 0.9, Ayer, "MERCADONA", "MERCADONA TOTAL 10,00"));

        var (_, t) = await Leer();

        Assert.Equal(h.Mercadona, t!.ProveedorId);
        Assert.Equal((h.Supermercado, "Supermercado", h.Alimentacion, "Alimentación"), (t.ConceptoId, t.ConceptoNombre, t.CategoriaId, t.CategoriaNombre));
        Assert.Equal((h.Tarjeta, "Tarjeta"), (t.FormaPagoId, t.FormaPagoNombre));
        Assert.False(t.FormaPagoDelTicket); // del historial
        Assert.Equal((h.Bbva, "BBVA"), (t.CuentaId, t.CuentaNombre));
    }

    [Fact]
    public async Task Si_el_ticket_dice_efectivo_manda_sobre_el_historial_y_la_cuenta_le_sigue()
    {
        var h = await CrearHistorialMercadona();
        _lector = new LectorFalso(new ReciboLeido(10m, 0.9, Ayer, "MERCADONA", "TOTAL 10,00\nEFECTIVO Eur. 10,00"));

        var (_, t) = await Leer();

        Assert.Equal(h.Supermercado, t!.ConceptoId);
        Assert.Equal(h.Efectivo, t.FormaPagoId);
        Assert.True(t.FormaPagoDelTicket);
        Assert.Equal(h.Caja, t.CuentaId);
    }

    [Fact]
    public async Task Proveedor_nuevo_solo_sugiere_la_forma_de_pago_del_ticket_y_su_cuenta_habitual()
    {
        var h = await CrearHistorialMercadona(); // la cuenta habitual del efectivo sale de cualquier proveedor
        _lector = new LectorFalso(new ReciboLeido(7.72m, 0.9, Ayer, "CAPRABO", "TOTAL Eur: 7,72\nEFECTIVO Eur. 7,72"));

        var (_, t) = await Leer();

        Assert.Null(t!.ProveedorId);
        Assert.Null(t.ConceptoId);
        Assert.Null(t.CategoriaId);
        Assert.Equal((h.Efectivo, "Efectivo"), (t.FormaPagoId, t.FormaPagoNombre));
        Assert.Equal((h.Caja, "Caja"), (t.CuentaId, t.CuentaNombre));
    }

    [Fact]
    public async Task Ticket_que_dice_tarjeta_y_efectivo_a_la_vez_no_sugiere_forma_de_pago_por_el_texto()
    {
        await CrearHistorialMercadona();
        _lector = new LectorFalso(new ReciboLeido(5m, 0.9, Ayer, "CAPRABO", "PAGO TARJETA 2,00 EFECTIVO 3,00"));

        var (_, t) = await Leer();

        Assert.Null(t!.FormaPagoId);
        Assert.False(t.FormaPagoDelTicket);
        Assert.Null(t.CuentaId);
    }

    // ---------- Helpers ----------

    private sealed record Historial(Guid Mercadona, Guid Supermercado, Guid Alimentacion, Guid Tarjeta, Guid Efectivo, Guid Bbva, Guid Caja);

    /// <summary>
    /// Mercadona: 2 veces Supermercado + Tarjeta + BBVA y 1 vez Ocio + Efectivo + Caja (la más reciente).
    /// </summary>
    private async Task<Historial> CrearHistorialMercadona()
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var u = UsuarioId.CreateFromDatabase(Usuario);
        Nombre N(string s) => Nombre.CreateFromDatabase(s);

        var mercadona = Proveedor.Create(N("Mercadona"), u);
        var alimentacion = Categoria.Create(N("Alimentación"), u);
        var ocio = Categoria.Create(N("Ocio"), u);
        var supermercado = Concepto.Create(N("Supermercado"), alimentacion.Id, u);
        var cine = Concepto.Create(N("Cine"), ocio.Id, u);
        var tarjeta = FormaPago.Create(N("Tarjeta"), u);
        var efectivo = FormaPago.Create(N("Efectivo"), u);
        var bbva = Cuenta.Create(N("BBVA"), Cantidad.CreateFromDatabase(0), u);
        var caja = Cuenta.Create(N("Caja"), Cantidad.CreateFromDatabase(0), u);
        db.AddRange(mercadona, alimentacion, ocio, supermercado, cine, tarjeta, efectivo, bbva, caja);

        Gasto G(int diasAtras, Concepto c, FormaPago f, Cuenta cu) => Gasto.Create(Cantidad.CreateFromDatabase(10),
            FechaRegistro.CreateFromDatabase(DateTime.Today.AddDays(-diasAtras)), c.Id, mercadona.Id, null, cu.Id, f.Id, u, null);
        db.AddRange(G(10, supermercado, tarjeta, bbva), G(5, supermercado, tarjeta, bbva), G(1, cine, efectivo, caja));
        await db.SaveChangesAsync();

        return new Historial(mercadona.Id.Value, supermercado.Id.Value, alimentacion.Id.Value, tarjeta.Id.Value, efectivo.Id.Value, bbva.Id.Value, caja.Id.Value);
    }

    // ---------- Helpers ----------

    private async Task<(int Status, TicketLeido? Ticket)> Leer()
    {
        var (status, valor) = await Enviar(1024, "image/jpeg");
        return (status, ((Result<TicketLeido>)valor!).Value);
    }

    private async Task<(int Status, Error Error)> LeerError(int bytes, string contentType)
    {
        var (status, valor) = await Enviar(bytes, contentType);
        return (status, ((Result)valor!).Error);
    }

    private async Task<(int Status, object? Valor)> Enviar(int bytes, string contentType)
    {
        await using var scope = _sp.CreateAsyncScope();
        var controller = new TicketsController(scope.ServiceProvider.GetRequiredService<ISender>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Usuario.ToString())], "test"))
                }
            }
        };
        var archivo = new FormFile(new MemoryStream(new byte[bytes]), 0, bytes, "file", "ticket")
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };

        var respuesta = (ObjectResult)await controller.Leer(new LeerTicketRequest { File = archivo }, CancellationToken.None);
        return (respuesta.StatusCode ?? 200, respuesta.Value);
    }

    private async Task<Guid> CrearProveedor(string nombre, Guid usuario)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        var proveedor = Proveedor.Create(Nombre.CreateFromDatabase(nombre), UsuarioId.CreateFromDatabase(usuario));
        db.Add(proveedor);
        await db.SaveChangesAsync();
        return proveedor.Id.Value;
    }

    private sealed class LectorFalso(ReciboLeido? recibo) : ILectorTickets
    {
        public Task<ReciboLeido?> LeerAsync(Stream archivo, CancellationToken cancellationToken = default) => Task.FromResult(recibo);
    }

    /// <summary>Cliente de Azure que responde siempre con un error HTTP (429 = cuota/límite agotado).</summary>
    private sealed class ClienteAzureFalso(int status) : DocumentIntelligenceClient
    {
        public override Task<Operation<AnalyzeResult>> AnalyzeDocumentAsync(
            WaitUntil waitUntil, AnalyzeDocumentOptions options, CancellationToken cancellationToken = default)
            => throw new RequestFailedException(status, "Too Many Requests", "429", null);
    }
}
