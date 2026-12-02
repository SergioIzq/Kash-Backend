namespace Kash.Application.Interfaces;

/// <summary>Claves de los avisos de la campana que el usuario ha leído o descartado.</summary>
public sealed record NotificacionesEstado(IReadOnlyList<string> Leidas, IReadOnlyList<string> Descartadas);

/// <summary>
/// Estado de los avisos de la campana por usuario, para que leer o descartar en un dispositivo valga en todos.
/// Los avisos se calculan al vuelo; aquí solo se guarda qué se hizo con cada clave.
/// </summary>
public interface INotificacionesEstadoService
{
    Task<NotificacionesEstado> GetAsync(Guid usuarioId, CancellationToken ct = default);

    /// <summary>Marca las claves como leídas y, si <paramref name="descartar"/>, también como descartadas.</summary>
    Task MarcarAsync(Guid usuarioId, IReadOnlyCollection<string> claves, bool descartar, CancellationToken ct = default);
}
