using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Kash.Api.Authentication;
using Kash.Api.Controllers;
using Kash.Application.Features.Gastos.Commands;
using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Services.Auth;
using Kash.Shared.Application.Interfaces;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SergioIzq.AspNetCore.Kernel.DependencyInjection;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Xunit;

namespace Kash.Tests;

/// <summary>
/// Tokens de API por HTTP, con la autenticación, la autorización y los controladores reales. Solo se sustituyen la
/// base de datos (SQLite) y MediatR, que apunta lo que le llega: si no recibe nada, la operación no se ejecutó.
/// </summary>
public sealed class ApiTokensTests : IAsyncLifetime
{
    private readonly SqliteConnection _conexion = new("Data Source=:memory:;Foreign Keys=False");
    private readonly SenderEspia _sender = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private Usuario _ana = null!;
    private Usuario _luis = null!;
    private CatalogoGasto _catalogo = null!;

    public async Task InitializeAsync()
    {
        await _conexion.OpenAsync();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["JwtSettings:SecretKey"] = "clave-de-prueba-solo-para-los-tests-de-kash",
            ["JwtSettings:Issuer"] = "Kash",
            ["JwtSettings:Audience"] = "Kash",
            ["JwtSettings:ExpirationMinutes"] = "60"
        });
        builder.Services.AddDbContext<KashDbContext>(o => o.UseSqlite(_conexion).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));
        builder.Services.AddSingleton<IApiTokenHasher, ApiTokenHasher>();
        builder.Services.AddScoped<IApiTokenService, ApiTokenService>();
        builder.Services.AddSingleton<ISender>(_sender);
        builder.Services.AddKernelJwtAuthentication(builder.Configuration);
        builder.Services.AddApiTokenAuthentication();
        builder.Services.AddControllers().AddApplicationPart(typeof(GastosController).Assembly);

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        await db.Database.EnsureCreatedAsync();
        _ana = NuevoUsuario("ana@example.com");
        _luis = NuevoUsuario("luis@example.com");
        db.AddRange(_ana, _luis);
        await db.SaveChangesAsync();
        _catalogo = await CrearCatalogoAsync(db, _ana.Id);
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
        await _conexion.DisposeAsync();
    }

    [Theory]
    [InlineData(PermisoApiToken.Lectura, "GET", "api/categorias/{id}", true)]
    [InlineData(PermisoApiToken.Lectura, "GET", "api/auth/me", true)]
    [InlineData(PermisoApiToken.Lectura, "POST", "api/gastos", false)]
    [InlineData(PermisoApiToken.Lectura, "DELETE", "api/gastos/{id}", false)]
    [InlineData(PermisoApiToken.Gastos, "GET", "api/categorias/{id}", true)]
    [InlineData(PermisoApiToken.Gastos, "POST", "api/gastos", true)]
    [InlineData(PermisoApiToken.Gastos, "PUT", "api/gastos/{id}", false)]
    [InlineData(PermisoApiToken.Gastos, "DELETE", "api/gastos/{id}", false)]
    [InlineData(PermisoApiToken.Gastos, "POST", "api/gastos/{id}/restaurar", false)]
    [InlineData(PermisoApiToken.Gastos, "POST", "api/ingresos", false)]
    [InlineData(PermisoApiToken.Gastos, "POST", "api/traspasos", false)]
    [InlineData(PermisoApiToken.Gastos, "POST", "api/gastos-programados", false)]
    [InlineData(PermisoApiToken.Total, "POST", "api/gastos", true)]
    [InlineData(PermisoApiToken.Total, "DELETE", "api/gastos/{id}", true)]
    [InlineData("desconocido", "GET", "api/categorias/{id}", false)]
    public async Task Cada_permiso_llega_solo_hasta_donde_debe(string permiso, string metodo, string ruta, bool permitido)
    {
        var token = await TokenAsync(_ana, permiso);

        var respuesta = await EnviarAsync(token, metodo, ruta.Replace("{id}", Guid.NewGuid().ToString()), metodo == "GET" ? null : Gasto(_catalogo));

        Assert.Equal(permitido, respuesta.StatusCode != HttpStatusCode.Forbidden);
        Assert.Equal(permitido ? 1 : 0, _sender.Recibidos.Count);
        if (!permitido) Assert.Equal("application/problem+json", respuesta.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Crear_otro_token_no_invalida_y_revocar_solo_afecta_al_elegido()
    {
        var atajo = await TokenAsync(_ana, PermisoApiToken.Total);
        var creado = await JsonAsync(await EnviarAsync(atajo, "POST", "api/auth/api-tokens", new { nombre = "  Synap ", permiso = "lectura" }));
        var synap = creado.GetProperty("token").GetString()!;
        Assert.StartsWith("kash_pat_", synap);

        var respuestaLista = await EnviarAsync(synap, "GET", "api/auth/api-tokens");
        var texto = await respuestaLista.Content.ReadAsStringAsync();
        Assert.Contains("\"Synap\"", texto);
        Assert.DoesNotContain("kash_pat_", texto);
        Assert.DoesNotContain("hash", texto, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, (await JsonAsync(respuestaLista)).GetArrayLength());

        var revocacion = await EnviarAsync(atajo, "DELETE", $"api/auth/api-tokens/{creado.GetProperty("id").GetString()}");
        Assert.Equal(HttpStatusCode.NoContent, revocacion.StatusCode);

        // Revocado: 401 también al escribir, no 403.
        Assert.Equal(HttpStatusCode.Unauthorized, (await EnviarAsync(synap, "GET", "api/auth/api-tokens")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await EnviarAsync(synap, "POST", "api/gastos", Gasto(_catalogo))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(atajo, "GET", "api/auth/api-tokens")).StatusCode);
    }

    [Theory]
    [InlineData(PermisoApiToken.Lectura)]
    [InlineData(PermisoApiToken.Gastos)]
    public async Task Un_token_limitado_no_gestiona_tokens(string permiso)
    {
        var token = await TokenAsync(_ana, permiso);
        var lista = await JsonAsync(await EnviarAsync(token, "GET", "api/auth/api-tokens"));
        var propio = lista[0].GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.Forbidden, (await EnviarAsync(token, "POST", "api/auth/api-tokens", new { nombre = "x", permiso = "total" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await EnviarAsync(token, "DELETE", $"api/auth/api-tokens/{propio}")).StatusCode);
        Assert.Equal(1, (await JsonAsync(await EnviarAsync(token, "GET", "api/auth/api-tokens"))).GetArrayLength());
    }

    [Fact]
    public async Task Los_tokens_de_otro_usuario_ni_se_ven_ni_se_revocan()
    {
        var ana = await TokenAsync(_ana, PermisoApiToken.Total);
        var luis = await TokenAsync(_luis, PermisoApiToken.Total);
        var idDeAna = (await JsonAsync(await EnviarAsync(ana, "GET", "api/auth/api-tokens")))[0].GetProperty("id").GetString();

        var listaDeLuis = await JsonAsync(await EnviarAsync(luis, "GET", "api/auth/api-tokens"));
        Assert.Equal(1, listaDeLuis.GetArrayLength());
        Assert.NotEqual(idDeAna, listaDeLuis[0].GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await EnviarAsync(luis, "DELETE", $"api/auth/api-tokens/{idDeAna}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(ana, "GET", "api/auth/api-tokens")).StatusCode);
    }

    [Theory]
    [InlineData(null, "lectura")]
    [InlineData("   ", "lectura")]
    [InlineData("1234567890123456789012345678901234567890123456789012345678901", "lectura")]
    [InlineData("Synap", null)]
    [InlineData("Synap", "admin")]
    public async Task Nombre_o_permiso_no_validos_no_crean_nada(string? nombre, string? permiso)
    {
        var token = await TokenAsync(_ana, PermisoApiToken.Total);

        Assert.Equal(HttpStatusCode.BadRequest, (await EnviarAsync(token, "POST", "api/auth/api-tokens", new { nombre, permiso })).StatusCode);
        Assert.Equal(1, (await JsonAsync(await EnviarAsync(token, "GET", "api/auth/api-tokens"))).GetArrayLength());
    }

    [Fact]
    public async Task El_permiso_de_gastos_no_da_de_alta_catalogos()
    {
        var token = await TokenAsync(_ana, PermisoApiToken.Gastos);
        CatalogoGasto deLuis;
        await using (var scope = _app.Services.CreateAsyncScope())
            deLuis = await CrearCatalogoAsync(scope.ServiceProvider.GetRequiredService<KashDbContext>(), _luis.Id);

        async Task<HttpStatusCode> Crear(CatalogoGasto c, string? concepto = null, string? proveedor = null) =>
            (await EnviarAsync(token, "POST", "api/gastos", Gasto(c, concepto, proveedor))).StatusCode;

        Assert.Equal(HttpStatusCode.Forbidden, await Crear(_catalogo with { ConceptoId = Guid.Empty }, concepto: "Nuevo"));
        Assert.Equal(HttpStatusCode.Forbidden, await Crear(_catalogo, proveedor: "Nuevo"));
        Assert.Equal(HttpStatusCode.BadRequest, await Crear(_catalogo with { ConceptoId = Guid.NewGuid() }, concepto: "Nuevo"));
        Assert.Equal(HttpStatusCode.BadRequest, await Crear(_catalogo with { CategoriaId = deLuis.CategoriaId }));
        Assert.Equal(HttpStatusCode.BadRequest, await Crear(_catalogo with { ConceptoId = deLuis.ConceptoId }));
        Assert.Equal(HttpStatusCode.BadRequest, await Crear(_catalogo with { CuentaId = deLuis.CuentaId }));
        Assert.Equal(HttpStatusCode.BadRequest, await Crear(_catalogo with { FormaPagoId = deLuis.FormaPagoId }));
        Assert.Equal(HttpStatusCode.BadRequest, await Crear(_catalogo with { ProveedorId = deLuis.ProveedorId }));
        Assert.Equal(HttpStatusCode.BadRequest, await Crear(_catalogo with { PersonaId = deLuis.PersonaId }));
        Assert.Empty(_sender.Recibidos);

        // Con identificadores correctos se crea, y el nombre que sobra no llega al handler.
        Assert.Equal(HttpStatusCode.Created, await Crear(_catalogo, concepto: "Otro nombre"));
        var comando = Assert.IsType<CreateGastoCommand>(Assert.Single(_sender.Recibidos));
        Assert.Null(comando.ConceptoNombre);
        Assert.Equal(_ana.Id.Value, comando.UsuarioId);
    }

    [Fact]
    public async Task Con_acceso_total_se_sigue_creando_por_nombre()
    {
        var token = await TokenAsync(_ana, PermisoApiToken.Total);

        await EnviarAsync(token, "POST", "api/gastos", Gasto(_catalogo with { ConceptoId = Guid.Empty }, concepto: "Nuevo"));

        Assert.Equal("Nuevo", Assert.IsType<CreateGastoCommand>(Assert.Single(_sender.Recibidos)).ConceptoNombre);
    }

    [Fact]
    public async Task La_sesion_no_se_ve_afectada_por_los_permisos()
    {
        var clave = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("clave-de-prueba-solo-para-los-tests-de-kash"));
        var sesion = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "Kash",
            Audience = "Kash",
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = _ana.Id.Value.ToString() },
            SigningCredentials = new SigningCredentials(clave, SecurityAlgorithms.HmacSha256)
        });

        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(sesion, "POST", "api/auth/api-tokens", new { nombre = "Synap", permiso = "gastos" })).StatusCode);
        await EnviarAsync(sesion, "POST", "api/gastos", Gasto(_catalogo with { ConceptoId = Guid.Empty }, concepto: "Nuevo"));
        Assert.Equal("Nuevo", Assert.IsType<CreateGastoCommand>(Assert.Single(_sender.Recibidos)).ConceptoNombre);
    }

    [Fact]
    public void Ninguna_accion_se_salta_la_comprobacion_del_permiso()
    {
        var acciones = typeof(GastosController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
            .ToList();
        Assert.NotEmpty(acciones);

        foreach (var accion in acciones)
        {
            var nombre = $"{accion.DeclaringType!.Name}.{accion.Name}";
            var anonima = accion.GetCustomAttribute<AllowAnonymousAttribute>() is not null
                || accion.DeclaringType.GetCustomAttribute<AllowAnonymousAttribute>() is not null;
            var reglas = accion.GetCustomAttributes<AuthorizeAttribute>().Concat(accion.DeclaringType.GetCustomAttributes<AuthorizeAttribute>()).ToList();

            Assert.True(anonima || reglas.Count > 0, $"{nombre} no exige autenticación");
            // Con política o roles propios no se aplica la política por defecto, que es la que mira el permiso.
            Assert.True(reglas.All(r => r.Policy is null && r.Roles is null), $"{nombre} no usa la política por defecto");
        }

        var abiertas = acciones.Where(m => m.GetCustomAttribute<PermiteTokenDeGastosAttribute>() is not null);
        Assert.Equal(nameof(GastosController.Create), Assert.Single(abiertas).Name);
    }

    // ---------- Ayudas ----------

    private static Usuario NuevoUsuario(string correo) => Usuario.Create(
        Email.Create(correo).Value, Nombre.Create("Prueba").Value, null, PasswordHash.CreateFromDatabase("hash-de-prueba"));

    private static async Task<CatalogoGasto> CrearCatalogoAsync(KashDbContext db, UsuarioId usuario)
    {
        var nombre = Nombre.Create("Prueba").Value;
        var categoria = Categoria.Create(nombre, usuario);
        var concepto = Concepto.Create(nombre, categoria.Id, usuario);
        var cuenta = Cuenta.Create(nombre, Cantidad.Create(0).Value, usuario);
        var formaPago = FormaPago.Create(nombre, usuario);
        var proveedor = Proveedor.Create(nombre, usuario);
        var persona = Persona.Create(nombre, usuario);
        db.AddRange(categoria, concepto, cuenta, formaPago, proveedor, persona);
        await db.SaveChangesAsync();
        return new CatalogoGasto(categoria.Id.Value, concepto.Id.Value, cuenta.Id.Value, formaPago.Id.Value, proveedor.Id.Value, persona.Id.Value);
    }

    private async Task<string> TokenAsync(Usuario usuario, string permiso)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var creado = await scope.ServiceProvider.GetRequiredService<IApiTokenService>()
            .CrearAsync(usuario.Id.Value, "Prueba", PermisoApiToken.EsValido(permiso) ? permiso : PermisoApiToken.Total);
        if (!PermisoApiToken.EsValido(permiso))
            await scope.ServiceProvider.GetRequiredService<KashDbContext>().ApiTokens
                .Where(t => t.Id == creado.Value.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.Permiso, permiso));
        return creado.Value.Token;
    }

    private static object Gasto(CatalogoGasto c, string? concepto = null, string? proveedor = null) => new
    {
        importe = 12.5m, fecha = "2026-12-23T00:00:00", categoriaId = c.CategoriaId, conceptoId = c.ConceptoId, cuentaId = c.CuentaId,
        formaPagoId = c.FormaPagoId, proveedorId = proveedor is null ? c.ProveedorId : null, personaId = c.PersonaId, usuarioId = Guid.Empty,
        conceptoNombre = concepto, proveedorNombre = proveedor
    };

    private Task<HttpResponseMessage> EnviarAsync(string token, string metodo, string ruta, object? cuerpo = null)
    {
        var peticion = new HttpRequestMessage(new HttpMethod(metodo), ruta) { Content = cuerpo is null ? null : JsonContent.Create(cuerpo) };
        peticion.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _http.SendAsync(peticion);
    }

    /// <summary>Cuerpo de la respuesta, sin el envoltorio <c>Result</c> del kernel si lo lleva.</summary>
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage respuesta)
    {
        Assert.True(respuesta.IsSuccessStatusCode, $"{(int)respuesta.StatusCode}: {await respuesta.Content.ReadAsStringAsync()}");
        var json = await respuesta.Content.ReadFromJsonAsync<JsonElement>();
        return json.ValueKind == JsonValueKind.Object && json.TryGetProperty("value", out var valor) ? valor : json;
    }

    private sealed class SenderEspia : ISender
    {
        public List<object> Recibidos { get; } = [];

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Recibidos.Add(request);
            object respuesta;
            if (typeof(TResponse) == typeof(Result<Guid>)) respuesta = Result.Success(Guid.NewGuid());
            else if (typeof(TResponse) == typeof(Result)) respuesta = Result.Success();
            else
                respuesta = typeof(Result).GetMethods().Single(m => m.Name == nameof(Result.Failure) && m.IsGenericMethod)
                    .MakeGenericMethod(typeof(TResponse).GetGenericArguments()[0]).Invoke(null, [Error.NotFound("prueba")])!;
            return Task.FromResult((TResponse)respuesta);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
