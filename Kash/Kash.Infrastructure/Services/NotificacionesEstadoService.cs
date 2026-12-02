using Kash.Application.Interfaces;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using Microsoft.EntityFrameworkCore;

namespace Kash.Infrastructure.Services;

/// <summary>
/// Leídas y descartadas de la campana en BD. Las claves dependen de la situación (mes, día, nivel…), así que las
/// antiguas dejan de usarse solas: se borran pasados 120 días sin tocarlas.
/// </summary>
public sealed class NotificacionesEstadoService : INotificacionesEstadoService
{
    public const int MaxLongitudClave = 200;
    public const int MaxClavesPorPeticion = 300;
    private static readonly TimeSpan Retencion = TimeSpan.FromDays(120);

    private readonly KashDbContext _db;

    public NotificacionesEstadoService(KashDbContext db) => _db = db;

    public async Task<NotificacionesEstado> GetAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var limite = DateTime.UtcNow - Retencion;
        await _db.NotificacionesEstado.Where(e => e.UsuarioId == usuarioId && e.FechaActualizacion < limite).ExecuteDeleteAsync(ct);

        var estados = await _db.NotificacionesEstado.AsNoTracking()
            .Where(e => e.UsuarioId == usuarioId)
            .Select(e => new { e.Clave, e.Leida, e.Descartada })
            .ToListAsync(ct);

        return new NotificacionesEstado(
            estados.Where(e => e.Leida).Select(e => e.Clave).ToList(),
            estados.Where(e => e.Descartada).Select(e => e.Clave).ToList());
    }

    public async Task MarcarAsync(Guid usuarioId, IReadOnlyCollection<string> claves, bool descartar, CancellationToken ct = default)
    {
        var validas = claves
            .Where(c => !string.IsNullOrWhiteSpace(c) && c.Length <= MaxLongitudClave)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxClavesPorPeticion)
            .ToList();
        if (validas.Count == 0) return;

        // Dos intentos: si otro dispositivo inserta la misma clave a la vez, la segunda pasada ya la actualiza.
        for (var intento = 0; ; intento++)
        {
            var ahora = DateTime.UtcNow;
            var existentes = await _db.NotificacionesEstado.AsNoTracking()
                .Where(e => e.UsuarioId == usuarioId && validas.Contains(e.Clave))
                .Select(e => e.Clave)
                .ToListAsync(ct);

            if (existentes.Count > 0)
            {
                // Descartar nunca se deshace desde aquí; marcar como leída no quita un descarte previo.
                await _db.NotificacionesEstado
                    .Where(e => e.UsuarioId == usuarioId && existentes.Contains(e.Clave))
                    .ExecuteUpdateAsync(u => u
                        .SetProperty(e => e.Leida, true)
                        .SetProperty(e => e.Descartada, e => e.Descartada || descartar)
                        .SetProperty(e => e.FechaActualizacion, ahora), ct);
            }

            var nuevas = validas.Except(existentes, StringComparer.Ordinal).ToList();
            if (nuevas.Count == 0) return;

            _db.NotificacionesEstado.AddRange(nuevas.Select(c => new NotificacionEstadoRecord
            {
                UsuarioId = usuarioId,
                Clave = c,
                Leida = true,
                Descartada = descartar,
                FechaActualizacion = ahora
            }));
            try
            {
                await _db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException) when (intento == 0)
            {
                _db.ChangeTracker.Clear();
            }
        }
    }
}
