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

    // Conexión bancaria (Enable Banking)
    public DbSet<BancaConfiguracionRecord> BancaConfiguraciones => Set<BancaConfiguracionRecord>();
    public DbSet<BancaAutorizacionRecord> BancaAutorizaciones => Set<BancaAutorizacionRecord>();
    public DbSet<BancaConexionRecord> BancaConexiones => Set<BancaConexionRecord>();
    public DbSet<BancaCuentaRecord> BancaCuentas => Set<BancaCuentaRecord>();
    public DbSet<BancaMovimientoRecord> BancaMovimientos => Set<BancaMovimientoRecord>();
    public DbSet<BancaVerificadoRecord> BancaVerificados => Set<BancaVerificadoRecord>();
    public DbSet<ProgramadoOcurrenciaRecord> ProgramadoOcurrencias => Set<ProgramadoOcurrenciaRecord>();
    public DbSet<DataProtectionKeyRecord> DataProtectionKeys => Set<DataProtectionKeyRecord>();

    // Notificaciones push (Web Push)
    public DbSet<PushSuscripcionRecord> PushSuscripciones => Set<PushSuscripcionRecord>();
    public DbSet<PushPreferenciaRecord> PushPreferencias => Set<PushPreferenciaRecord>();
    public DbSet<PushAvisoEnviadoRecord> PushAvisosEnviados => Set<PushAvisoEnviadoRecord>();

    // Avisos de la campana leídos o descartados (sincronizados entre dispositivos)
    public DbSet<NotificacionEstadoRecord> NotificacionesEstado => Set<NotificacionEstadoRecord>();

    // Tokens de API personales
    public DbSet<ApiTokenRecord> ApiTokens => Set<ApiTokenRecord>();

    protected override Assembly DomainAssembly => typeof(Gasto).Assembly;

    /// <summary>
    /// Borrado lógico: el Remove que hace el DeleteCommandHandler del kernel sobre un movimiento se
    /// guarda como UPDATE de deleted_at. El saldo ya lo ha revertido el evento de dominio del borrado.
    /// </summary>
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries<IMovimientoEliminable>().Where(e => e.State == EntityState.Deleted))
        {
            entry.State = EntityState.Unchanged;
            var deletedAt = entry.Property(nameof(IMovimientoEliminable.DeletedAt));
            deletedAt.CurrentValue = DateTime.UtcNow;
            deletedAt.IsModified = true;
        }

        return base.SaveChangesAsync(cancellationToken);
    }
}
