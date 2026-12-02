using Kash.Api.Authentication;
using Kash.Api.Controllers;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Kash.Application;
using Kash.Application.Interfaces;
using Hangfire;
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
    });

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

    // Purga diaria de la papelera (movimientos eliminados fuera de Kash:Papelera:VentanaRestauracion)
    app.Services.GetRequiredService<IRecurringJobManager>()
        .AddOrUpdate<IPapeleraService>("papelera-purga", s => s.PurgarAsync(CancellationToken.None), Cron.Daily());

    // Lectura automática de los bancos conectados: cada hora en punto, solo las conexiones a las que les toca
    // (cada una cada 6 horas, el máximo que permiten los bancos sin el usuario presente).
    app.Services.GetRequiredService<IRecurringJobManager>()
        .AddOrUpdate<IBancaService>("banca-sincronizacion", s => s.SincronizarTodasAsync(CancellationToken.None), Cron.Hourly());

    // Avisos push (solo a usuarios con algún dispositivo suscrito), en hora de Madrid:
    // presupuestos al 80 % / 100 % cada hora, programados de mañana a las 19:00 y resumen del mes el día 1 a las 9:00.
    var horaEspana = new RecurringJobOptions { TimeZone = Kash.Infrastructure.Services.AvisosPushService.ZonaHoraria };
    var jobs = app.Services.GetRequiredService<IRecurringJobManager>();
    jobs.AddOrUpdate<IAvisosPushService>("push-presupuestos", s => s.RevisarPresupuestosAsync(CancellationToken.None), "15 * * * *", horaEspana);
    jobs.AddOrUpdate<IAvisosPushService>("push-programados-manana", s => s.AvisarProgramadosDeMananaAsync(CancellationToken.None), "0 19 * * *", horaEspana);
    jobs.AddOrUpdate<IAvisosPushService>("push-resumen-mensual", s => s.EnviarResumenMensualAsync(CancellationToken.None), "0 9 1 * *", horaEspana);

    app.UseSerilogRequestLogging();

    // Middleware de manejo de excepciones y resultados (PRIMERO)
    app.UseKernelExceptionHandling();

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
