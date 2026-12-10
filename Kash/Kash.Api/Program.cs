using Kash.Api.Authentication;
using Kash.Api.Controllers;
using Kash.Api.Filters;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Kash.Application;
using Kash.Application.Interfaces;
using Hangfire;
using Hangfire.Storage;
using Kash.Infrastructure;
using Kash.Infrastructure.Configuration;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.TypesHandlers;
using Kash.Shared.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using SergioIzq.AspNetCore.Kernel.DependencyInjection;
using SergioIzq.AspNetCore.Kernel.Middleware;
using SergioIzq.Logging.HtmlFile;
using Dapper;
using Serilog;
using System.Text.Json.Serialization;

// Nombre del esquema del token de API personal (ver token-personal-api) y del policy scheme que
// enruta entre él y el JWT de sesión del Kernel según la forma del Bearer recibido.
const string ApiTokenSchemeName = "ApiToken";
const string SmartBearerSchemeName = "SmartBearer";

// LOGGER DE ARRANQUE (consola; el definitivo HTML lo configura UseKernelSerilog)
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

Log.Information("🚀 Iniciando Kash API en .NET 10...");

BootstrapExtensions.SetKernelCulture("es-ES");

// QuestPDF: licencia Community (gratuita para uso individual / <$1M facturación).
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

try
{
    var builder = WebApplication.CreateSlimBuilder(args);

    builder.UseKernelSerilog("Kash");
    builder.WebHost.ConfigureKernelKestrel();

    // Bootstrap del kernel: CORS, JSON (minimal APIs + MVC), validación de modelos,
    // Swagger con Bearer, compresión y política de cookies
    builder.Services.AddKernelCors("sergioizq.com");
    builder.Services.AddKernelJsonOptions(AppJsonSerializerContext.Default);
    builder.Services.AddKernelControllers(AppJsonSerializerContext.Default);
    builder.Services.AddKernelModelValidation();
    builder.Services.AddKernelSwagger();
    builder.Services.AddKernelResponseCompression();
    builder.Services.AddKernelCookiePolicy(builder.Environment);

    // Dapper + Mapster (específico de Kash: type handlers de sus Ids y mapeos de sus VOs)
    DefaultTypeMap.MatchNamesWithUnderscores = true;
    DapperTypeHandlerRegistration.RegisterGuidValueObjectHandlers();
    MapsterConfig.RegisterMapsterConfiguration(builder.Services);

    builder.Services.AddHtmlFileLogging(opts => builder.Configuration.GetSection("HtmlFileLog").Bind(opts));

    builder.Services.AddApplication();
    builder.Services.AddSharedApplication();
    builder.Services.AddInfrastructure(builder.Configuration);

    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

    builder.Services.AddKernelHangfire(connectionString!);
    builder.Services.AddDistributedMemoryCache(); // Simplificado para que no falle si no hay Redis
    builder.Services.AddKernelJwtAuthentication(builder.Configuration);

    // Token de API personal (token-personal-api): esquema adicional + policy scheme que enruta
    // entre el JWT de sesión del Kernel y el token de API según la forma del Bearer recibido
    // (un JWT siempre tiene 3 segmentos separados por '.'; el token de API, base64url, no).
    // No se toca AddKernelJwtAuthentication (paquete externo); en su lugar se sustituye el
    // esquema por defecto que ese método configuró, para que [Authorize] siga funcionando igual
    // en todos los controladores sin anotar cada uno con dos esquemas.
    builder.Services.AddAuthentication()
        .AddScheme<ApiTokenAuthenticationSchemeOptions, ApiTokenAuthenticationHandler>(ApiTokenSchemeName, _ => { })
        .AddPolicyScheme(SmartBearerSchemeName, "JWT de sesión o token de API personal", options =>
        {
            options.ForwardDefaultSelector = context =>
            {
                var authHeader = context.Request.Headers.Authorization.ToString();

                if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    return JwtBearerDefaults.AuthenticationScheme;
                }

                var token = authHeader["Bearer ".Length..].Trim();
                var isJwtShaped = token.Count(c => c == '.') == 2;

                return isJwtShaped ? JwtBearerDefaults.AuthenticationScheme : ApiTokenSchemeName;
            };
        });

    builder.Services.Configure<AuthenticationOptions>(options =>
    {
        options.DefaultAuthenticateScheme = SmartBearerSchemeName;
        options.DefaultChallengeScheme = SmartBearerSchemeName;
    });

    builder.Services.AddKernelHealthChecks(connectionString); // /health comprueba MySQL de verdad
    // Lectura de tickets (Azure F0, cuota mensual limitada): unas 10 por minuto y usuario.
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy(TicketsController.PoliticaLectura, context => RateLimitPartition.GetFixedWindowLimiter(
            context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "anonimo",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
        // Endpoints anónimos de auth, por IP del cliente (la real gracias a UseForwardedHeaders).
        options.AddPolicy(AuthController.PoliticaLogin, context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "sin-ip",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
        options.AddPolicy(AuthController.PoliticaCorreo, context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "sin-ip",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(15) }));
    });

    // Detrás del proxy del host: la IP real llega en X-Forwarded-For. Solo se confía en el último salto.
    // ponytail: confía en cualquier proxy (la API está en el puerto 8080 del host); si ese puerto queda
    // expuesto a Internet, la IP se puede falsear: entonces poner KnownProxies con la IP del proxy.
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });

    // page/pageSize acotados en todos los endpoints paginados.
    builder.Services.Configure<MvcOptions>(options => options.Filters.Add<PaginacionFilter>());

    // --------------------------------------------------------------------------------
    // PIPELINE DE LA APP
    // --------------------------------------------------------------------------------
    var app = builder.Build();

    if (builder.Configuration.GetValue("Database:ApplyMigrationsOnStartup", true))
    {
        Log.Information("Aplicando migraciones pendientes de la base de datos...");
        await using var scope = app.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        await dbContext.Database.MigrateAsync();
    }

    // Gastos/ingresos programados se planificaban dos veces: con su hangfire_job_id (handler de creación) y con su id
    // (event handler, ya borrado). El job duplicado creaba el gasto dos veces y no se quitaba al editar ni al borrar.
    // Además, los jobs de programados creados antes de fijar TZ=Europe/Madrid quedaron en UTC (se ejecutan 1-2 h
    // antes de lo previsto, y DateTime.Today del handler puede ser el día anterior): se reprograman en hora de Madrid.
    // ponytail: limpieza única al arrancar (idempotente); borrar este bloque cuando ya se haya desplegado una vez.
    {
        await using var scope = app.Services.CreateAsyncScope();
        using var conexion = scope.ServiceProvider.GetRequiredService<SergioIzq.Infrastructure.Kernel.Persistence.IDbConnectionFactory>().CreateConnection();
        var programados = (await conexion.QueryAsync<(Guid Id, string? JobId)>(
            "SELECT id, hangfire_job_id FROM gastos_programados UNION ALL SELECT id, hangfire_job_id FROM ingresos_programados")).ToList();
        var recurrentes = app.Services.GetRequiredService<IRecurringJobManager>();
        foreach (var (id, jobId) in programados)
        {
            if (!string.Equals(id.ToString(), jobId, StringComparison.OrdinalIgnoreCase)) recurrentes.RemoveIfExists(id.ToString());
        }

        // Gastos/ingresos van por hangfire_job_id; los traspasos, por su id.
        var traspasos = await conexion.QueryAsync<Guid>("SELECT id FROM traspasos_programados");
        var ids = programados.Where(p => p.JobId != null).Select(p => p.JobId!).Concat(traspasos.Select(t => t.ToString()));
        var zona = Kash.Infrastructure.Services.AvisosPushService.ZonaHoraria;
        using var hangfire = app.Services.GetRequiredService<JobStorage>().GetConnection();
        foreach (var job in hangfire.GetRecurringJobs(ids))
        {
            if (job.Removed || job.Job is null || job.Cron is null || job.TimeZoneId == zona.Id) continue;
            recurrentes.AddOrUpdate(job.Id, job.Job, job.Cron, new RecurringJobOptions { TimeZone = zona });
        }
    }

    // Purga diaria de la papelera (movimientos eliminados fuera de Kash:Papelera:VentanaRestauracion)
    app.Services.GetRequiredService<IRecurringJobManager>()
        .AddOrUpdate<IPapeleraService>("papelera-purga", s => s.PurgarAsync(CancellationToken.None), Cron.Daily());

    // Lectura automática de los bancos conectados: cada hora en punto, solo las conexiones a las que les toca
    // (cada una cada 6 horas, el máximo que permiten los bancos sin el usuario presente).
    app.Services.GetRequiredService<IRecurringJobManager>()
        .AddOrUpdate<IBancaService>("banca-sincronizacion", s => s.SincronizarTodasAsync(CancellationToken.None), Cron.Hourly());

    // Avisos push (solo a usuarios con algún dispositivo suscrito), en hora de Madrid:
    // presupuestos al 80 % / 100 % cada hora, programados de mañana a las 19:00 y resumen del mes el día 1 a las 9:00.
    // Programado que agota los reintentos (el movimiento no se registró): aviso push a su dueño.
    GlobalJobFilters.Filters.Add(new Kash.Infrastructure.Services.ProgramadoFallidoFilter());

    var horaEspana = new RecurringJobOptions { TimeZone = Kash.Infrastructure.Services.AvisosPushService.ZonaHoraria };
    var jobs = app.Services.GetRequiredService<IRecurringJobManager>();
    jobs.AddOrUpdate<IAvisosPushService>("push-presupuestos", s => s.RevisarPresupuestosAsync(CancellationToken.None), "15 * * * *", horaEspana);
    jobs.AddOrUpdate<IAvisosPushService>("push-programados-manana", s => s.AvisarProgramadosDeMananaAsync(CancellationToken.None), "0 19 * * *", horaEspana);
    jobs.AddOrUpdate<IAvisosPushService>("push-resumen-mensual", s => s.EnviarResumenMensualAsync(CancellationToken.None), "0 9 1 * *", horaEspana);
    // Programados esperados del banco cuya ventana pasó: vencida y aviso (o se crean si la conexión ya no está sana).
    jobs.AddOrUpdate<IOcurrenciasProgramadoService>("programados-vencidos", s => s.ProcesarVencidasAsync(CancellationToken.None), "0 8 * * *", horaEspana);

    app.UseForwardedHeaders();
    app.UseSerilogRequestLogging();

    // Middleware de manejo de excepciones y resultados (PRIMERO)
    app.UseKernelExceptionHandling();

    // Dos guardados a la vez sobre el saldo de la misma cuenta (token de concurrencia en CuentaConfiguration):
    // el segundo se revierte entero; se responde 409 para que el cliente reintente en vez de un 500.
    app.Use(async (context, next) =>
    {
        try { await next(); }
        catch (DbUpdateConcurrencyException) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            context.Response.ContentType = "application/problem+json";
            await context.Response.WriteAsync("""{"status":409,"title":"Conflicto","detail":"La cuenta se modificó a la vez desde otro sitio. Vuelve a intentarlo."}""");
        }
    });

    // CORS debe ir temprano
    app.UseCors(builder.Environment.IsDevelopment() ? "LocalhostPolicy" : "ProductionPolicy");

    app.UseStaticFiles(); // Importante para Swagger UI (CSS/JS)
    app.UseCookiePolicy();

    app.UseResponseCompression();

    app.UseKernelSwaggerUI("Kash API v1"); // solo en Development

    // Dashboard de Hangfire protegido por el filtro del kernel (libre en dev, 403 en prod)
    app.UseKernelHangfireDashboard();

    app.UseAuthentication();
    app.UseAuthorization();

    // Después de la autenticación: la política de tickets se reparte por usuario.
    app.UseRateLimiter();

    app.MapControllers();
    app.MapHealthChecks("/health");

    app.MapGet("/", () => Results.Redirect("/swagger"));

    Log.Information("🎯 Iniciando servidor...");
    await app.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "❌ Error fatal al iniciar");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}


// .NET 10: Source Generator Context optimizado para JSON
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false,
    GenerationMode = JsonSourceGenerationMode.Metadata | JsonSourceGenerationMode.Serialization,
    PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip
)]
[JsonSerializable(typeof(object))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(decimal))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(float))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(DateTime))]
[JsonSerializable(typeof(DateTimeOffset))]
[JsonSerializable(typeof(Guid))]
[JsonSerializable(typeof(Dictionary<string, object>))]
[JsonSerializable(typeof(List<object>))]
[JsonSerializable(typeof(string[]))]
internal partial class AppJsonSerializerContext : JsonSerializerContext
{
}
