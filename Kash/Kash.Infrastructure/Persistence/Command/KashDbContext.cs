using System.Reflection;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command.Entities;
using SergioIzq.Infrastructure.Kernel.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kash.Infrastructure.Persistence.Command;

/// <summary>
/// DbContext de Kash. Toda la mecánica (registro de entidades por convención, configuraciones
/// del assembly, strip de _domainEvents, índice único en Id, SaveChanges optimizado) vive en
/// <see cref="KernelDbContext"/> — aquí solo se indica dónde están las entidades de dominio.
/// </summary>
public class KashDbContext : KernelDbContext
{
    public KashDbContext(DbContextOptions<KashDbContext> options)
        : base(options)
    {
    }

    public DbSet<MovimientoExtraRecord> MovimientosExtra => Set<MovimientoExtraRecord>();
    public DbSet<ObjetivoAhorroRecord> ObjetivosAhorro => Set<ObjetivoAhorroRecord>();

    protected override Assembly DomainAssembly => typeof(Gasto).Assembly;
}
