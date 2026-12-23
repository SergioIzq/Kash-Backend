using System.Data;
using System.Linq.Expressions;
using System.Reflection;
using Dapper;
using Hangfire;
using Kash.Application;
using Kash.Application.Features.Categorias.Commands;
using Kash.Application.Features.Categorias.Queries;
using Kash.Application.Features.Clientes.Commands;
using Kash.Application.Features.Clientes.Queries;
using Kash.Application.Features.Conceptos.Commands;
using Kash.Application.Features.Conceptos.Queries;
using Kash.Application.Features.Cuentas.Commands;
using Kash.Application.Features.Cuentas.Queries;
using Kash.Application.Features.FormasPago.Commands;
using Kash.Application.Features.FormasPago.Queries;
using Kash.Application.Features.Gastos.Commands;
using Kash.Application.Features.Gastos.Queries;
using Kash.Application.Features.GastosProgramados.Commands;
using Kash.Application.Features.GastosProgramados.Commands.Execute;
using Kash.Application.Features.GastosProgramados.Queries;
using Kash.Application.Features.Ingresos.Commands;
using Kash.Application.Features.Ingresos.Queries;
using Kash.Application.Features.IngresosProgramados.Commands;
using Kash.Application.Features.IngresosProgramados.Queries;
using Kash.Application.Features.Inversiones.Commands;
using Kash.Application.Features.Inversiones.Queries;
using Kash.Application.Features.MovimientosExtra;
using Kash.Application.Features.ObjetivosAhorro;
using Kash.Application.Features.Personas.Commands;
using Kash.Application.Features.Personas.Queries;
using Kash.Application.Features.PresupuestosCategoria.Commands;
using Kash.Application.Features.Proveedores.Commands;
using Kash.Application.Features.Proveedores.Queries;
using Kash.Application.Features.ReglasCategorizacion.Commands;
using Kash.Application.Features.ReglasCategorizacion.Queries;
using Kash.Application.Features.Traspasos.Commands;
using Kash.Application.Features.Traspasos.Queries;
using Kash.Application.Features.TraspasosProgramados.Commands;
using Kash.Application.Features.TraspasosProgramados.Queries;
using Kash.Infrastructure;
using Kash.Infrastructure.Persistence;
using Kash.Infrastructure.Persistence.Command;
using Kash.Shared.Application;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Services;
using SergioIzq.Domain.Kernel.Abstractions.Enums;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Infrastructure.Kernel.Persistence;
using SergioIzq.Infrastructure.Kernel.Persistence.Interceptors;
using Xunit;

namespace Kash.Tests;

/// <summary>
/// Dos usuarios sobre el registro real de la API (AddApplication + AddInfrastructure): nadie lee, cambia, borra ni
/// referencia lo del otro. Solo se sustituyen MySQL por SQLite en memoria, Hangfire, los ficheros y la sesión.
/// </summary>
public sealed class PropiedadTests : IAsyncLifetime
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();

    private readonly string _cadena = $"Data Source=propiedad-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Foreign Keys=False";
    private readonly Sesion _sesion = new();
    private SqliteConnection _conexion = null!; // mantiene viva la base de datos en memoria
    private ServiceProvider _sp = null!;
    private Refs _a = null!, _b = null!;

    static PropiedadTests()
    {
        // EF guarda los Guid como texto en SQLite; Dapper tiene que leerlos y escribirlos igual.
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        SqlMapper.RemoveTypeMap(typeof(Guid));
        SqlMapper.RemoveTypeMap(typeof(Guid?));
        SqlMapper.AddTypeHandler(new GuidTexto());
    }

    public async Task InitializeAsync()
    {
        _conexion = Fabrica.Abrir(_cadena);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Server=127.0.0.1;Port=1;Database=x;User=x;Password=x", // no se usa
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddApplication();
        services.AddSharedApplication();
        services.AddInfrastructure(config);
        services.AddDistributedMemoryCache();
        foreach (var d in services.Where(d => d.ServiceType.IsGenericType && d.ServiceType.Name.Contains("Options")
                     && d.ServiceType.GenericTypeArguments.Contains(typeof(KashDbContext))).ToList())
            services.Remove(d);
        services.AddDbContext<KashDbContext>((sp, o) => o.UseSqlite(_cadena).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .AddInterceptors(sp.GetRequiredService<DomainEventDispatcherInterceptor>(), sp.GetRequiredService<CacheInvalidationInterceptor>()));
        services.Replace(ServiceDescriptor.Singleton<IDbConnectionFactory>(new Fabrica(_cadena)));
        services.Replace(ServiceDescriptor.Singleton<IJobSchedulingService, SinHangfire>());
        services.AddSingleton<IRecurringJobManager, SinJobs>();
        services.Replace(ServiceDescriptor.Singleton<IFileStorageService, SinFicheros>());
        services.Replace(ServiceDescriptor.Singleton<IUserContext>(_sesion));
        _sp = services.BuildServiceProvider();

        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<KashDbContext>().Database.EnsureCreatedAsync();
        CrearUsuario(A);
        CrearUsuario(B);
        (_a, _b) = (await CrearRefs(A), await CrearRefs(B));
    }

    public async Task DisposeAsync()
    {
        await _sp.DisposeAsync();
        await _conexion.DisposeAsync();
    }

    // ---------- Acceso por id ----------

    /// <summary>Alta con datos propios, y edición, borrado y lectura de un id.</summary>
    private sealed record Caso(string Tabla, Func<Refs, object> Alta, Func<Guid, Refs, object> Editar, Func<Guid, object> Borrar, Func<Guid, Guid, object>? Leer);

    private static readonly Dictionary<string, Caso> Casos = new()
    {
        ["Categoria"] = new("categorias", r => new CreateCategoriaCommand { Nombre = Unico(), UsuarioId = r.Usuario },
            (id, _) => new UpdateCategoriaCommand { Id = id, Nombre = Unico() }, id => new DeleteCategoriaCommand(id), (id, _) => new GetCategoriaByIdQuery(id)),
        ["Cliente"] = new("clientes", r => new CreateClienteCommand(Unico(), r.Usuario),
            (id, _) => new UpdateClienteCommand { Id = id, Nombre = Unico() }, id => new DeleteClienteCommand(id), (id, _) => new GetClienteByIdQuery(id)),
        ["Concepto"] = new("conceptos", r => new CreateConceptoCommand { Nombre = Unico(), CategoriaId = r.Categoria, UsuarioId = r.Usuario },
            (id, r) => new UpdateConceptoCommand { Id = id, Nombre = Unico(), CategoriaId = r.Categoria }, id => new DeleteConceptoCommand(id), (id, _) => new GetConceptoByIdQuery(id)),
        ["Cuenta"] = new("cuentas", r => new CreateCuentaCommand { Nombre = Unico(), Saldo = 100, UsuarioId = r.Usuario },
            (id, _) => new UpdateCuentaCommand { Id = id, Nombre = Unico() }, id => new DeleteCuentaCommand(id), (id, _) => new GetCuentaByIdQuery(id)),
        ["FormaPago"] = new("formas_pago", r => new CreateFormaPagoCommand { Nombre = Unico(), UsuarioId = r.Usuario },
            (id, _) => new UpdateFormaPagoCommand { Id = id, Nombre = Unico() }, id => new DeleteFormaPagoCommand(id), (id, _) => new GetFormaPagoByIdQuery(id)),
        ["Persona"] = new("personas", r => new CreatePersonaCommand { Nombre = Unico(), UsuarioId = r.Usuario },
            (id, _) => new UpdatePersonaCommand { Id = id, Nombre = Unico() }, id => new DeletePersonaCommand(id), (id, _) => new GetPersonaByIdQuery(id)),
        ["Proveedor"] = new("proveedores", r => new CreateProveedorCommand { Nombre = Unico(), UsuarioId = r.Usuario },
            (id, _) => new UpdateProveedorCommand { Id = id, Nombre = Unico() }, id => new DeleteProveedorCommand(id), (id, _) => new GetProveedorByIdQuery(id)),
        ["Gasto"] = new("gastos", r => NuevoGasto(r), (id, r) => EditarGasto(id, r), id => new DeleteGastoCommand(id), (id, u) => new GetGastoByIdQuery(id) { UsuarioId = u }),
        ["Ingreso"] = new("ingresos", r => NuevoIngreso(r), (id, r) => EditarIngreso(id, r), id => new DeleteIngresoCommand(id), (id, u) => new GetIngresoByIdQuery(id) { UsuarioId = u }),
        ["Traspaso"] = new("traspasos", r => NuevoTraspaso(r), (id, r) => EditarTraspaso(id, r), id => new DeleteTraspasoCommand(id), (id, u) => new GetTraspasoByIdQuery(id) { UsuarioId = u }),
        ["GastoProgramado"] = new("gastos_programados", r => NuevoGastoProgramado(r), (id, r) => EditarGastoProgramado(id, r),
            id => new DeleteGastoProgramadoCommand(id), (id, _) => new GetGastoProgramadoByIdQuery(id)),
        ["IngresoProgramado"] = new("ingresos_programados", r => NuevoIngresoProgramado(r), (id, r) => EditarIngresoProgramado(id, r),
            id => new DeleteIngresoProgramadoCommand(id), (id, _) => new GetIngresoProgramadoByIdQuery(id)),
        ["TraspasoProgramado"] = new("traspasos_programados", r => NuevoTraspasoProgramado(r), (id, r) => EditarTraspasoProgramado(id, r),
            id => new DeleteTraspasoProgramadoCommand(id), (id, _) => new GetTraspasoProgramadoByIdQuery(id)),
        ["Inversion"] = new("inversiones",
            _ => new CreateInversionCommand { Nombre = Unico(), Ticker = "TCK", Tipo = "accion", Cantidad = 1, PrecioCompra = 1, Moneda = "EUR", FechaCompra = DateTime.Today },
            (id, _) => new UpdateInversionCommand { Id = id, Nombre = Unico(), Ticker = "TCK", Tipo = "accion", Cantidad = 2, PrecioCompra = 1, Moneda = "EUR", FechaCompra = DateTime.Today },
            id => new DeleteInversionCommand(id), (id, _) => new GetInversionByIdQuery(id)),
        ["Regla"] = new("reglas_categorizacion", r => new CreateReglaCategorizacionCommand { Patron = Unico(), Tipo = "gasto", CategoriaNombre = "c", UsuarioId = r.Usuario },
            (id, _) => new UpdateReglaCategorizacionCommand { Id = id, Patron = Unico(), Tipo = "gasto", CategoriaNombre = "c" },
            id => new DeleteReglaCategorizacionCommand(id), (id, _) => new GetReglaCategorizacionByIdQuery(id)),
        ["Presupuesto"] = new("presupuestos_categoria", r => new CreatePresupuestoCategoriaCommand { CategoriaId = r.Categoria, ImporteMensual = 100, UsuarioId = r.Usuario },
            (id, _) => new UpdatePresupuestoCategoriaCommand { Id = id, ImporteMensual = 1 }, id => new DeletePresupuestoCategoriaCommand(id), null),
        ["Objetivo"] = new("objetivos_ahorro", r => new CrearObjetivoAhorroCommand(Unico(), 100, 1, null, r.Cuenta) { UsuarioId = r.Usuario },
            (id, r) => new ActualizarObjetivoAhorroCommand(id, Unico(), 1, 0, null, r.Cuenta) { UsuarioId = r.Usuario },
            id => new EliminarObjetivoAhorroCommand(id) { UsuarioId = B }, null),
    };

    public static TheoryData<string> Entidades => new(Casos.Keys);

    [Theory, MemberData(nameof(Entidades))]
    public async Task Un_elemento_ajeno_no_se_lee_ni_se_cambia_ni_se_borra(string entidad)
    {
        var caso = Casos[entidad];
        var id = await Alta(A, caso.Alta(_a));
        if (caso.Leer is not null) Bien(await Enviar(A, caso.Leer(id, A))); // el dueño deja la caché cargada
        var antes = Fila(caso.Tabla, id);

        if (caso.Leer is not null) NoEncontrado(await Enviar(B, caso.Leer(id, B)));
        NoEncontrado(await Enviar(B, caso.Editar(id, _b)));
        NoEncontrado(await Enviar(B, caso.Borrar(id)));

        Assert.Equal(antes, Fila(caso.Tabla, id));
    }

    [Theory, MemberData(nameof(Entidades))]
    public async Task El_dueño_sigue_pudiendo_con_lo_suyo(string entidad)
    {
        var caso = Casos[entidad];
        var id = await Alta(B, caso.Alta(_b));
        var alta = Fila(caso.Tabla, id);

        if (caso.Leer is not null) Bien(await Enviar(B, caso.Leer(id, B)));
        Bien(await Enviar(B, caso.Editar(id, _b)));
        var editada = Fila(caso.Tabla, id);
        Assert.NotEqual(alta, editada);
        Assert.Equal(B, Dueño(caso.Tabla, id)); // editar no cambia el dueño

        Bien(await Enviar(B, caso.Borrar(id)));
        Assert.NotEqual(editada, Fila(caso.Tabla, id));
    }

    [Fact]
    public async Task Eliminar_una_cuenta_inexistente_da_404()
        => NoEncontrado(await Enviar(B, new DeleteCuentaCommand(Guid.NewGuid())));

    // ---------- Referencias ----------

    private static readonly Dictionary<string, (string Tabla, Func<Refs, object> Alta, Func<Guid, Refs, object>? Editar)> ConReferencias = new()
    {
        ["Gasto"] = ("gastos", r => NuevoGasto(r), (id, r) => EditarGasto(id, r)),
        ["Ingreso"] = ("ingresos", r => NuevoIngreso(r), (id, r) => EditarIngreso(id, r)),
        ["Traspaso"] = ("traspasos", r => NuevoTraspaso(r), (id, r) => EditarTraspaso(id, r)),
        ["GastoProgramado"] = ("gastos_programados", r => NuevoGastoProgramado(r), (id, r) => EditarGastoProgramado(id, r)),
        ["IngresoProgramado"] = ("ingresos_programados", r => NuevoIngresoProgramado(r), (id, r) => EditarIngresoProgramado(id, r)),
        ["TraspasoProgramado"] = ("traspasos_programados", r => NuevoTraspasoProgramado(r), (id, r) => EditarTraspasoProgramado(id, r)),
        ["Concepto"] = (Casos["Concepto"].Tabla, Casos["Concepto"].Alta, Casos["Concepto"].Editar),
        ["Presupuesto"] = (Casos["Presupuesto"].Tabla, Casos["Presupuesto"].Alta, null), // al editar no se cambia la categoría
        ["Objetivo"] = (Casos["Objetivo"].Tabla, Casos["Objetivo"].Alta, Casos["Objetivo"].Editar),
    };

    public static TheoryData<string, string> Referencias()
    {
        string[] comunes = ["Categoria", "Concepto", "Persona", "Cuenta", "FormaPago"];
        var datos = new TheoryData<string, string>();
        foreach (var e in new[] { "Gasto", "GastoProgramado" }) foreach (var r in comunes.Append("Proveedor")) datos.Add(e, r);
        foreach (var e in new[] { "Ingreso", "IngresoProgramado" }) foreach (var r in comunes.Append("Cliente")) datos.Add(e, r);
        foreach (var e in new[] { "Traspaso", "TraspasoProgramado" }) foreach (var r in new[] { "Cuenta", "Cuenta2" }) datos.Add(e, r);
        datos.Add("Concepto", "Categoria");
        datos.Add("Presupuesto", "Categoria");
        datos.Add("Objetivo", "Cuenta");
        return datos;
    }

    [Theory, MemberData(nameof(Referencias))]
    public async Task Una_referencia_ajena_se_rechaza_sin_guardar_ni_mover_saldos(string entidad, string referencia)
    {
        var (tabla, alta, editar) = ConReferencias[entidad];
        var id = await Alta(B, alta(_b));
        var mezcla = _b.Con(referencia, _a);
        var (antes, filas, saldos) = (Fila(tabla, id), Contar(tabla), Saldos());

        NoEncontrado(await Enviar(B, alta(mezcla)));
        if (editar is not null) NoEncontrado(await Enviar(B, editar(id, mezcla)));

        Assert.Equal(antes, Fila(tabla, id));
        Assert.Equal(filas, Contar(tabla));
        Assert.Equal(saldos, Saldos());
    }

    [Fact]
    public async Task Compartir_un_gasto_o_liquidar_con_una_persona_ajena_se_rechaza()
    {
        var gasto = await Alta(B, NuevoGasto(_b));

        NoEncontrado(await Enviar(B, new GuardarMovimientoExtraCommand("gasto", gasto, null, _a.Persona, 5) { UsuarioId = B }));
        NoEncontrado(await Enviar(B, new LiquidarPersonaCommand(_a.Persona) { UsuarioId = B }));

        Assert.Equal(0, Contar("movimientos_extra"));
    }

    [Fact]
    public async Task Un_id_inexistente_se_rechaza_aunque_lleve_nombre_y_solo_el_nombre_sigue_creando()
    {
        var (gastos, categorias) = (Contar("gastos"), Contar("categorias"));

        NoEncontrado(await Enviar(B, NuevoGasto(_b) with { CategoriaId = Guid.NewGuid(), CategoriaNombre = "Nueva" }));
        Assert.Equal((gastos, categorias), (Contar("gastos"), Contar("categorias")));

        Bien(await Enviar(B, NuevoGasto(_b) with { CategoriaId = Guid.Empty, CategoriaNombre = "Nueva", ConceptoId = Guid.Empty, ConceptoNombre = "Nuevo" }));
        Assert.Equal((gastos + 1, categorias + 1), (Contar("gastos"), Contar("categorias")));
    }

    // ---------- Dueño ----------

    [Theory]
    [InlineData("Categoria")]
    [InlineData("Cliente")]
    [InlineData("Concepto")]
    [InlineData("Cuenta")]
    [InlineData("FormaPago")]
    [InlineData("Persona")]
    [InlineData("Proveedor")]
    [InlineData("Traspaso")]
    public async Task No_se_crea_a_nombre_de_otro_usuario(string entidad)
    {
        var caso = Casos[entidad];
        var filas = Contar(caso.Tabla);

        NoEncontrado(await Enviar(B, caso.Alta(_b with { Usuario = A })));
        Assert.Equal(filas, Contar(caso.Tabla));
    }

    [Fact]
    public async Task Sin_indicar_usuario_se_crea_a_nombre_de_la_sesion()
    {
        // El controlador rellena el usuario; aquí se comprueba que un Guid vacío no se toma por otro usuario.
        var r = await Enviar(B, new CreateCategoriaCommand { Nombre = Unico(), UsuarioId = Guid.Empty });
        Assert.NotEqual(ErrorType.NotFound, r.Error?.Type);
    }

    // ---------- Programados sin sesión (Hangfire) ----------

    [Fact]
    public async Task Un_programado_se_ejecuta_sin_sesion_con_su_dueño()
    {
        var programado = await Alta(B, NuevoGastoProgramado(_b));
        var (filas, saldo) = (Contar("gastos"), Saldo(_b.Cuenta));

        Bien(await Enviar(null, new ExecuteGastoProgramadoCommand(programado)));

        Assert.Equal(filas + 1, Contar("gastos"));
        Assert.Equal(1L, Escalar($"SELECT COUNT(*) FROM gastos WHERE id_usuario = '{Texto(B)}'"));
        Assert.Equal(saldo - 10, Saldo(_b.Cuenta));
    }

    [Fact]
    public async Task Un_programado_con_una_cuenta_ajena_no_se_ejecuta()
    {
        var programado = await Alta(B, NuevoGastoProgramado(_b));
        Escalar($"UPDATE gastos_programados SET id_cuenta = '{Texto(_a.Cuenta)}' WHERE id = '{Texto(programado)}'"); // dato cruzado de antes del cambio
        var (filas, saldos) = (Contar("gastos"), Saldos());

        await Assert.ThrowsAsync<InvalidOperationException>(() => Enviar(null, new ExecuteGastoProgramadoCommand(programado)));

        Assert.Equal(filas, Contar("gastos"));
        Assert.Equal(saldos, Saldos());
    }

    // ---------- Vigilancia ----------

    /// <summary>
    /// Ids que PropiedadBehavior no comprueba porque no hace falta: su consulta filtra por usuario o no vienen del cliente.
    /// Antes de añadir uno, confírmalo; si apunta a una entidad del usuario, va en Propiedad.Referencias.
    /// </summary>
    private static readonly string[] SinRiesgo =
    [
        "GetInversionByIdQuery.Id", // el handler comprueba el dueño
        "RestaurarMovimientoCommand.Id",
        "ActualizarObjetivoAhorroCommand.Id",
        "AportarObjetivoAhorroCommand.Id",
        "EliminarObjetivoAhorroCommand.Id",
        "GuardarMovimientoExtraCommand.MovimientoId",
        "SubirTicketCommand.MovimientoId",
        "DeshacerImportacionCommand.GastoIds", // borra con DeleteGastoCommand / DeleteIngresoCommand, que sí se comprueban
        "DeshacerImportacionCommand.IngresoIds",
        // Filtros de una consulta que ya va por id_usuario.
        "GetGastosExcelQuery.ConceptoIds",
        "GetGastosExcelQuery.CategoriaIds",
        "GetGastosExcelQuery.ProveedorIds",
        "GetGastosExcelQuery.PersonaIds",
        "GetIngresosExcelQuery.ConceptoIds",
        "GetIngresosExcelQuery.CategoriaIds",
        "GetIngresosExcelQuery.ClienteIds",
        "GetIngresosExcelQuery.PersonaIds",
        // Los rellena el servidor: ids de Hangfire (sin endpoint) y el usuario de la sesión.
        "ExecuteGastoProgramadoCommand.GastoProgramadoId",
        "ExecuteIngresoProgramadoCommand.hangfireId",
        "ExecuteTraspasoProgramadoCommand.TraspasoProgramadoId",
        "GetUserProfileQuery.UserId",
        "UpdateUserProfileCommand.UserId",
        "UploadAvatarCommand.UserId",
    ];

    [Fact]
    public void Ninguna_peticion_tiene_un_id_sin_comprobar()
    {
        var sinComprobar =
            from t in typeof(CreateGastoCommand).Assembly.GetTypes()
            where typeof(IBaseRequest).IsAssignableFrom(t) && !t.IsAbstract
            let comprobadas = Propiedad.PorComprobar(t).Select(x => x.Propiedad.Name).Append("UsuarioId").ToHashSet(StringComparer.OrdinalIgnoreCase)
            from ruta in Ids(t, "", [])
            where !comprobadas.Contains(ruta)
            select $"{t.Name}.{ruta}";

        var encontrados = sinComprobar.ToList();
        var (nuevos, sobran) = (encontrados.Except(SinRiesgo).ToList(), SinRiesgo.Except(encontrados).ToList());
        Assert.True(nuevos.Count == 0, "Ids sin comprobar:\n" + string.Join('\n', nuevos));
        Assert.True(sobran.Count == 0, "Excepciones que ya no existen:\n" + string.Join('\n', sobran));
    }

    /// <summary>Propiedades Guid de una petición, también dentro de listas y de los objetos que lleva.</summary>
    private static IEnumerable<string> Ids(Type tipo, string prefijo, Type[] vistos)
    {
        foreach (var p in tipo.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var t = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            if (t != typeof(string) && t.GetInterfaces().Append(t).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)) is { } lista)
                t = Nullable.GetUnderlyingType(lista.GenericTypeArguments[0]) ?? lista.GenericTypeArguments[0];
            if (t == typeof(Guid)) yield return prefijo + p.Name;
            else if (t.Namespace?.StartsWith("Kash") == true && !t.IsEnum && !vistos.Contains(t))
                foreach (var id in Ids(t, $"{prefijo}{p.Name}.", [.. vistos, t])) yield return id;
        }
    }

    // ---------- Datos ----------

    private sealed record Refs(Guid Usuario, Guid Categoria, Guid Concepto, Guid Cuenta, Guid Cuenta2, Guid FormaPago, Guid Persona, Guid Proveedor, Guid Cliente)
    {
        /// <summary>Las mismas referencias con una de otro usuario.</summary>
        public Refs Con(string referencia, Refs otro) => referencia switch
        {
            "Categoria" => this with { Categoria = otro.Categoria },
            "Concepto" => this with { Concepto = otro.Concepto },
            "Cuenta" => this with { Cuenta = otro.Cuenta },
            "Cuenta2" => this with { Cuenta2 = otro.Cuenta2 },
            "FormaPago" => this with { FormaPago = otro.FormaPago },
            "Persona" => this with { Persona = otro.Persona },
            "Proveedor" => this with { Proveedor = otro.Proveedor },
            "Cliente" => this with { Cliente = otro.Cliente },
            _ => throw new ArgumentOutOfRangeException(nameof(referencia)),
        };
    }

    /// <summary>Solo lo obligatorio: hay altas que comprueban que el usuario existe.</summary>
    private void CrearUsuario(Guid id)
    {
        using var k = _conexion.CreateCommand();
        k.CommandText = "SELECT group_concat(name) FROM pragma_table_info('usuarios') WHERE \"notnull\" = 1 AND name <> 'id'";
        var columnas = ((string)k.ExecuteScalar()!).Split(',');
        var valores = columnas.Select(c => c == "correo" ? $"'{id:N}@example.com'" : c.Contains("fecha") ? "'2026-01-01 00:00:00'" : "'0'");
        Escalar($"INSERT INTO usuarios (id,{string.Join(',', columnas)}) VALUES ('{Texto(id)}',{string.Join(',', valores)})");
    }

    private async Task<Refs> CrearRefs(Guid u)
    {
        var categoria = await Alta(u, new CreateCategoriaCommand { Nombre = Unico(), UsuarioId = u });
        return new(u, categoria,
            await Alta(u, new CreateConceptoCommand { Nombre = Unico(), CategoriaId = categoria, UsuarioId = u }),
            await Alta(u, new CreateCuentaCommand { Nombre = Unico(), Saldo = 1000, UsuarioId = u }),
            await Alta(u, new CreateCuentaCommand { Nombre = Unico(), Saldo = 1000, UsuarioId = u }),
            await Alta(u, new CreateFormaPagoCommand { Nombre = Unico(), UsuarioId = u }),
            await Alta(u, new CreatePersonaCommand { Nombre = Unico(), UsuarioId = u }),
            await Alta(u, new CreateProveedorCommand { Nombre = Unico(), UsuarioId = u }),
            await Alta(u, new CreateClienteCommand(Unico(), u)));
    }

    private static string Unico() => "n" + Guid.NewGuid().ToString("N")[..10];

    private static CreateGastoCommand NuevoGasto(Refs r) => new()
    {
        Importe = 10, Fecha = DateTime.Today, CategoriaId = r.Categoria, ConceptoId = r.Concepto, ProveedorId = r.Proveedor,
        PersonaId = r.Persona, CuentaId = r.Cuenta, FormaPagoId = r.FormaPago, UsuarioId = r.Usuario,
    };

    private static UpdateGastoCommand EditarGasto(Guid id, Refs r) => new()
    {
        Id = id, Importe = 1, Fecha = DateTime.Today, CategoriaId = r.Categoria, ConceptoId = r.Concepto, ProveedorId = r.Proveedor,
        PersonaId = r.Persona, CuentaId = r.Cuenta, FormaPagoId = r.FormaPago, UsuarioId = r.Usuario, Descripcion = "editado",
    };

    private static CreateIngresoCommand NuevoIngreso(Refs r) => new()
    {
        Importe = 10, Fecha = DateTime.Today, CategoriaId = r.Categoria, ConceptoId = r.Concepto, ClienteId = r.Cliente,
        PersonaId = r.Persona, CuentaId = r.Cuenta, FormaPagoId = r.FormaPago, UsuarioId = r.Usuario,
    };

    private static UpdateIngresoCommand EditarIngreso(Guid id, Refs r) => new()
    {
        Id = id, Importe = 1, Fecha = DateTime.Today, CategoriaId = r.Categoria, ConceptoId = r.Concepto, ClienteId = r.Cliente,
        PersonaId = r.Persona, CuentaId = r.Cuenta, FormaPagoId = r.FormaPago, UsuarioId = r.Usuario, Descripcion = "editado",
    };

    private static CreateTraspasoCommand NuevoTraspaso(Refs r) => new()
        { CuentaOrigenId = r.Cuenta, CuentaDestinoId = r.Cuenta2, UsuarioId = r.Usuario, Importe = 10, Fecha = DateTime.Today };

    private static UpdateTraspasoCommand EditarTraspaso(Guid id, Refs r) => new()
        { Id = id, CuentaOrigenId = r.Cuenta, CuentaDestinoId = r.Cuenta2, Importe = 1, FechaEjecucion = DateTime.Today };

    private static CreateGastoProgramadoCommand NuevoGastoProgramado(Refs r) => new()
    {
        Importe = 10, Frecuencia = "MENSUAL", FechaEjecucion = DateTime.Today.AddDays(3), CategoriaId = r.Categoria, ConceptoId = r.Concepto,
        ProveedorId = r.Proveedor, PersonaId = r.Persona, CuentaId = r.Cuenta, FormaPagoId = r.FormaPago, UsuarioId = r.Usuario,
    };

    private static UpdateGastoProgramadoCommand EditarGastoProgramado(Guid id, Refs r) => new()
    {
        Id = id, Importe = 1, Frecuencia = "MENSUAL", FechaEjecucion = DateTime.Today.AddDays(3), CategoriaId = r.Categoria, ConceptoId = r.Concepto,
        ProveedorId = r.Proveedor, PersonaId = r.Persona, CuentaId = r.Cuenta, FormaPagoId = r.FormaPago, UsuarioId = r.Usuario,
    };

    private static CreateIngresoProgramadoCommand NuevoIngresoProgramado(Refs r) => new()
    {
        Importe = 10, Frecuencia = "MENSUAL", FechaEjecucion = DateTime.Today.AddDays(3), CategoriaId = r.Categoria, ConceptoId = r.Concepto,
        ClienteId = r.Cliente, PersonaId = r.Persona, CuentaId = r.Cuenta, FormaPagoId = r.FormaPago, UsuarioId = r.Usuario,
    };

    private static UpdateIngresoProgramadoCommand EditarIngresoProgramado(Guid id, Refs r) => new()
    {
        Id = id, Importe = 1, Frecuencia = "MENSUAL", FechaEjecucion = DateTime.Today.AddDays(3), CategoriaId = r.Categoria, ConceptoId = r.Concepto,
        ClienteId = r.Cliente, PersonaId = r.Persona, CuentaId = r.Cuenta, FormaPagoId = r.FormaPago, UsuarioId = r.Usuario,
    };

    private static CreateTraspasoProgramadoCommand NuevoTraspasoProgramado(Refs r) => new()
    {
        CuentaOrigenId = r.Cuenta, CuentaDestinoId = r.Cuenta2, Importe = 10, FechaEjecucion = DateTime.Today.AddDays(3),
        Frecuencia = "MENSUAL", UsuarioId = r.Usuario, Activo = true,
    };

    private static UpdateTraspasoProgramadoCommand EditarTraspasoProgramado(Guid id, Refs r) => new()
    {
        Id = id, CuentaOrigenId = r.Cuenta, CuentaDestinoId = r.Cuenta2, Importe = 1, FechaEjecucion = DateTime.Today.AddDays(3),
        Frecuencia = "MENSUAL", UsuarioId = r.Usuario, HangfireJobId = "x", Activo = true,
    };

    // ---------- Helpers ----------

    private async Task<Result> Enviar(Guid? usuario, object peticion)
    {
        _sesion.UserId = usuario;
        await using var scope = _sp.CreateAsyncScope(); // un scope por petición, como en la API
        return (Result)(await scope.ServiceProvider.GetRequiredService<ISender>().Send(peticion))!;
    }

    private async Task<Guid> Alta(Guid usuario, object peticion)
    {
        var r = await Enviar(usuario, peticion);
        Bien(r);
        return ((Result<Guid>)r).Value;
    }

    private static void Bien(Result r) => Assert.True(r.IsSuccess, r.IsFailure ? r.Error.ToString() : null);

    private static void NoEncontrado(Result r)
    {
        Assert.True(r.IsFailure);
        Assert.Equal(ErrorType.NotFound, r.Error.Type);
    }

    private static string Texto(Guid id) => id.ToString().ToUpperInvariant();

    private object? Escalar(string sql)
    {
        using var k = _conexion.CreateCommand();
        k.CommandText = sql;
        return k.ExecuteScalar();
    }

    private long Contar(string tabla) => (long)Escalar($"SELECT COUNT(*) FROM {tabla}")!;
    private decimal Saldo(Guid cuenta) => Convert.ToDecimal(Escalar($"SELECT saldo FROM cuentas WHERE id = '{Texto(cuenta)}'"), System.Globalization.CultureInfo.InvariantCulture);
    private (decimal, decimal, decimal, decimal) Saldos() => (Saldo(_a.Cuenta), Saldo(_a.Cuenta2), Saldo(_b.Cuenta), Saldo(_b.Cuenta2));
    private Guid Dueño(string tabla, Guid id) => Guid.Parse((string)Escalar($"SELECT id_usuario FROM {tabla} WHERE id = '{Texto(id)}'")!);

    private string Fila(string tabla, Guid id)
    {
        using var k = _conexion.CreateCommand();
        k.CommandText = $"SELECT * FROM {tabla} WHERE id = '{Texto(id)}'";
        using var r = k.ExecuteReader();
        return r.Read() ? string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => $"{r.GetName(i)}={r.GetValue(i)}")) : "(no existe)";
    }

    private sealed class Sesion : IUserContext
    {
        public Guid? UserId { get; set; }
    }

    private sealed class Fabrica(string cadena) : IDbConnectionFactory
    {
        public IDbConnection CreateConnection() => Abrir(cadena);

        public static SqliteConnection Abrir(string cadena)
        {
            var c = new SqliteConnection(cadena);
            c.Open();
            c.CreateFunction("UTC_TIMESTAMP", () => DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));
            return c;
        }
    }

    private sealed class GuidTexto : SqlMapper.TypeHandler<Guid>
    {
        public override void SetValue(IDbDataParameter p, Guid v) => (p.DbType, p.Value) = (DbType.String, Texto(v));
        public override Guid Parse(object v) => v is byte[] b ? new Guid(b) : Guid.Parse((string)v);
    }

    private sealed class SinHangfire : IJobSchedulingService
    {
        public string GenerateJobId() => Guid.NewGuid().ToString();
        public Task ScheduleRecurringJobAsync(string jobId, DateTime fecha, string cron, Expression<Func<Task>> metodo) => Task.CompletedTask;
        public Task RemoveRecurringJobAsync(string jobId) => Task.CompletedTask;
        public Task UpdateRecurringJobAsync(string jobId, DateTime fecha, string cron, Expression<Func<Task>> metodo) => Task.CompletedTask;
        public bool JobExists(string jobId) => true;
    }

    private sealed class SinFicheros : IFileStorageService
    {
        public Task<string> SaveFileAsync(Stream fileStream, string fileName, string contentType, string containerName) => Task.FromResult(fileName);
        public Task DeleteFileAsync(string? fileRoute, string containerName) => Task.CompletedTask;
    }

    private sealed class SinJobs : IRecurringJobManager
    {
        public void AddOrUpdate(string id, Hangfire.Common.Job job, string cron, RecurringJobOptions opciones) { }
        public void Trigger(string id) { }
        public void RemoveIfExists(string id) { }
    }
}
