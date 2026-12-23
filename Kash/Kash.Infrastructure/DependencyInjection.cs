using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Query;
using Kash.Infrastructure.Services.Auth;
using Kash.Shared.Application.Interfaces;
using SergioIzq.AspNetCore.Kernel.DependencyInjection;
using SergioIzq.Infrastructure.Kernel.DependencyInjection;
using SergioIzq.Infrastructure.Kernel.Persistence;
using SergioIzq.Infrastructure.Kernel.Persistence.Interceptors;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Reflection;
using ApplicationInterface = Kash.Application.Interfaces;

namespace Kash.Infrastructure
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddInfrastructure(
                this IServiceCollection services,
           IConfiguration configuration)
        {
            var connectionString = SqlDbConnectionFactory.Construir(configuration.GetConnectionString("DefaultConnection") ?? string.Empty); // misma cadena que Dapper = un solo pool
            var serverVersion = new MySqlServerVersion(new Version(8, 0, 43));

            services.AddKernelUnitOfWork(); // IUnitOfWork + DomainEventDispatcherInterceptor (Scoped)
            services.AddScoped<Kash.Infrastructure.Persistence.CacheInvalidationInterceptor>();

            services.AddDbContext<KashDbContext>((sp, options) =>
  {
      var interceptor = sp.GetRequiredService<DomainEventDispatcherInterceptor>();

      options.UseMySql(connectionString, serverVersion, mySqlOptions =>
               {
                   mySqlOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                   mySqlOptions.MaxBatchSize(100);
                   mySqlOptions.CommandTimeout(30);
                   mySqlOptions.EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null);
               })
   .AddInterceptors(interceptor, sp.GetRequiredService<Kash.Infrastructure.Persistence.CacheInvalidationInterceptor>());

      // Configuración de ambiente
      if (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Development")
      {
          options.EnableSensitiveDataLogging();
          options.EnableDetailedErrors();
      }
      else
      {
          options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
      }
  });

            // SergioIzq.Infrastructure.Kernel.UnitOfWork pide un DbContext genérico por constructor;
            // AddDbContext<KashDbContext> solo registra el tipo concreto, así que lo exponemos también.
            services.AddScoped<DbContext>(sp => sp.GetRequiredService<KashDbContext>());

            // NUEVO: Registrar MediatR handlers desde Infrastructure (Event Handlers)
            services.AddMediatR(cfg =>
             cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly())
                    );

            // Nadie lee, cambia ni referencia datos de otro usuario: se comprueba antes de cada handler.
            services.AddScoped(typeof(MediatR.IPipelineBehavior<,>), typeof(Persistence.PropiedadBehavior<,>));

            // 2️⃣ DAPPER: Factory Pattern (Quirúrgico)
            // Eliminamos services.AddScoped<IDbConnection> para evitar conexiones vivas innecesarias.
            services.AddScoped<IDbConnectionFactory, SqlDbConnectionFactory>();

            // 4️⃣ Servicios del kernel: caché, email en cola, scheduler Hangfire,
            // validador de dominio, warm-up de BD, y los servicios web
            // (IUserContext por claims, IPasswordHasher, IFileStorageService en wwwroot)
            services.AddKernelCache();
            services.AddKernelEmail(configuration);
            services.AddKernelJobScheduling();
            services.AddKernelDomainValidator();
            services.AddKernelDatabaseWarmup();
            services.AddKernelUserContext();
            services.AddKernelPasswordHasher();
            services.AddKernelFileStorage();

            // 5️⃣ Auth específica de Kash: adapter de IJwtTokenGenerator(Usuario) sobre el
            // generador genérico del kernel (KernelJwtTokenGenerator lo registra
            // AddKernelJwtAuthentication en Program.cs)
            services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();

            // 6️⃣ Repositorios Manuales (Dashboard + Reportes)
            services.AddScoped<ApplicationInterface.IDashboardRepository, DashboardRepository>();
            services.AddScoped<ApplicationInterface.IReporteRepository, ReporteRepository>();
            services.AddScoped<ApplicationInterface.IConceptoPaginadoRepository, ConceptoPaginadoRepository>();
            services.AddScoped<ApplicationInterface.IGastoHabitualesRepository, GastoHabitualesRepository>();
            services.AddScoped<ApplicationInterface.IIngresoHabitualesRepository, IngresoHabitualesRepository>();
            services.AddScoped<ApplicationInterface.IGastoSugerenciaRepository, GastoSugerenciaRepository>();
            services.AddScoped<ApplicationInterface.IIngresoSugerenciaRepository, IngresoSugerenciaRepository>();
            services.AddScoped<ApplicationInterface.IGastoExportRepository, GastoExportRepository>();
            services.AddScoped<ApplicationInterface.IIngresoExportRepository, IngresoExportRepository>();
            services.AddScoped<ApplicationInterface.IGastoPeriodoRepository, GastoPeriodoRepository>();
            services.AddScoped<ApplicationInterface.IIngresoPeriodoRepository, IngresoPeriodoRepository>();
            services.AddScoped<ApplicationInterface.IPresupuestoCategoriaRepository, PresupuestoCategoriaRepository>();
            services.AddScoped<ApplicationInterface.IMovimientoExtraRepository, MovimientoExtraRepository>();
            services.AddScoped<ApplicationInterface.IObjetivoAhorroRepository, ObjetivoAhorroRepository>();
            services.AddScoped<ApplicationInterface.IPresupuestoPdfGenerator, Reporting.PresupuestoPdfGenerator>();
            services.AddScoped<ApplicationInterface.IPresupuestoExcelGenerator, Reporting.PresupuestoExcelGenerator>();
            services.AddScoped<ApplicationInterface.IGastoExcelGenerator, Reporting.GastoExcelGenerator>();
            services.AddScoped<ApplicationInterface.IIngresoExcelGenerator, Reporting.IngresoExcelGenerator>();

            // 7️⃣ Repositorios Automáticos (Scrutor, vía SergioIzq.Infrastructure.Kernel)
            services.AddKernelRepositories(Assembly.GetExecutingAssembly());

            // 8️⃣ Scrutor: Servicios Infraestructura específicos de Kash
            services.Scan(scan => scan
              .FromAssemblies(Assembly.GetExecutingAssembly())
            .AddClasses(classes => classes.InNamespaces("Kash.Infrastructure.Services")
             .Where(c => !c.IsNested && !typeof(BackgroundService).IsAssignableFrom(c)))
          .AsImplementedInterfaces()
                     .WithScopedLifetime());

            // Conexión bancaria (Enable Banking): cliente HTTP y cifrado de las claves privadas de cada usuario.
            // El anillo de claves de Data Protection va a la BD para sobrevivir a los despliegues de Docker.
            services.AddHttpClient<ApplicationInterface.IEnableBankingClient, Banca.EnableBankingClient>(c =>
            {
                c.BaseAddress = new Uri(Banca.EnableBankingClient.BaseUrl);
                c.Timeout = TimeSpan.FromSeconds(60);
            });
            services.AddDataProtection().SetApplicationName("Kash");
            services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(sp =>
                new ConfigureOptions<KeyManagementOptions>(o =>
                    o.XmlRepository = new Banca.DataProtectionKeyRepository(sp.GetRequiredService<IServiceScopeFactory>())));

            // HttpClient para resolución ISIN → Ticker (Yahoo Finance)
            services.AddHttpClient("YahooFinance", c =>
                c.BaseAddress = new Uri("https://query1.finance.yahoo.com"));

            // Notificaciones Web Push (PushService): los servicios push responden rápido; no bloquear la sincronización.
            services.AddHttpClient(nameof(Services.PushService), c => c.Timeout = TimeSpan.FromSeconds(15));

            return services;
        }
    }
}
