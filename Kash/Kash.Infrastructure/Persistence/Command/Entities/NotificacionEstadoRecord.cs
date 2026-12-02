namespace Kash.Infrastructure.Persistence.Command.Entities;

/// <summary>
/// Estado de un aviso de la campana para un usuario (leído o descartado), compartido entre sus dispositivos.
/// La clave la genera el frontend a partir de la situación (p. ej. <c>pres:{categoria}:{mes}:{nivel}</c>):
/// si la situación cambia es otra clave, y el aviso vuelve a salir.
/// </summary>
public sealed class NotificacionEstadoRecord
{
    public Guid UsuarioId { get; set; }
    public string Clave { get; set; } = null!;
    public bool Leida { get; set; }
    public bool Descartada { get; set; }
    public DateTime FechaActualizacion { get; set; }
}
