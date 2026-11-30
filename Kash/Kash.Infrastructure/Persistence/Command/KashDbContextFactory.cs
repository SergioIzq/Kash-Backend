using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace Kash.Infrastructure.Persistence.Command;

public sealed class KashDbContextFactory : IDesignTimeDbContextFactory<KashDbContext>
{
    private const string ApiUserSecretsId = "3fb068f7-3fcc-4d94-8192-ee019271fb76";

    public KashDbContext CreateDbContext(string[] args)
    {
        var apiDirectory = FindApiDirectory();
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Development";
        var configuration = new ConfigurationBuilder()
            .SetBasePath(apiDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environment}.json", optional: true)
            .AddJsonFile(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "UserSecrets", ApiUserSecretsId, "secrets.json"), optional: true)
            .AddEnvironmentVariables()
            .Build();

        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");

        var options = new DbContextOptionsBuilder<KashDbContext>()
            .UseMySql(connectionString, new MySqlServerVersion(new Version(8, 0, 43)))
            .Options;

        return new KashDbContext(options);
    }

    private static string FindApiDirectory()
    {
        for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory()); directory is not null; directory = directory.Parent)
        {
            var nestedApiDirectory = Path.Combine(directory.FullName, "Kash.Api");
            if (File.Exists(Path.Combine(nestedApiDirectory, "Kash.Api.csproj")))
                return nestedApiDirectory;

            if (File.Exists(Path.Combine(directory.FullName, "Kash.Api.csproj")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("No se encontró el proyecto Kash.Api para cargar su configuración de base de datos.");
    }
}
