using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SergioIzq.Application.Kernel.Services;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Kash.Infrastructure.Persistence;

/// <summary>
/// El kernel cachea listados por usuario ("list_version:{Entidad}:{usuario}") y cada elemento ("{Entidad}:{id}"), pero
/// solo invalida desde sus handlers CRUD. Todo lo demás (el saldo de la cuenta que cambian los event handlers al crear
/// un gasto, los jobs de Hangfire sin usuario en contexto, FindOrCreate de conceptos/proveedores...) dejaba la caché
/// vieja hasta 2 minutos. Aquí se invalida lo que se guarde, venga de donde venga.
/// </summary>
public sealed class CacheInvalidationInterceptor(ICacheService cache) : SaveChangesInterceptor
{
    private List<string> _claves = [];

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        _claves = eventData.Context is null ? [] : ClavesAfectadas(eventData.Context.ChangeTracker);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        foreach (var clave in _claves) await cache.RemoveAsync(clave);
        _claves = [];
        return await base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        _claves = eventData.Context is null ? [] : ClavesAfectadas(eventData.Context.ChangeTracker);
        return base.SavingChanges(eventData, result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        foreach (var clave in _claves) cache.RemoveAsync(clave).GetAwaiter().GetResult();
        _claves = [];
        return base.SavedChanges(eventData, result);
    }

    internal static List<string> ClavesAfectadas(ChangeTracker tracker)
    {
        var claves = new HashSet<string>();
        foreach (var entry in tracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            var nombre = entry.Metadata.ClrType.Name;
            if (ComoGuid(Valor(entry, "Id")) is { } id) claves.Add($"{nombre}:{id}");
            if (ComoGuid(Valor(entry, "UsuarioId") ?? Valor(entry, "IdUsuario")) is { } usuario) claves.Add($"list_version:{nombre}:{usuario}");
        }
        return [.. claves];
    }

    private static object? Valor(EntityEntry entry, string propiedad) =>
        entry.Metadata.FindProperty(propiedad) is { } p ? entry.Property(p.Name).CurrentValue : null;

    private static Guid? ComoGuid(object? valor) => valor switch
    {
        IGuidValueObject vo => vo.Value,
        Guid g => g,
        _ => null
    };
}
