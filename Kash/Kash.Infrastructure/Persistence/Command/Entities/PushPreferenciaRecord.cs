namespace Kash.Infrastructure.Persistence.Command.Entities;

/// <summary>Qué avisos push quiere recibir el usuario (en todos sus dispositivos). Sin fila, todos activos.</summary>
public sealed class PushPreferenciaRecord
{
    public Guid UsuarioId { get; set; }
    public bool Banco { get; set; } = true;
    public bool Presupuesto { get; set; } = true;
    public bool Programados { get; set; } = true;
    public bool Resumen { get; set; } = true;
    public DateTime FechaActualizacion { get; set; }
}

/// <summary>
/// Avisos ya enviados que no deben repetirse (p. ej. "presupuesto de Ocio al 80 % en 2026-12"). La clave es única
/// por usuario: insertarla es lo que reserva el envío, así dos ejecuciones del job no avisan dos veces.
/// </summary>
public sealed class PushAvisoEnviadoRecord
{
    public Guid Id { get; set; }
    public Guid UsuarioId { get; set; }
    public string Clave { get; set; } = null!;
    public DateTime Fecha { get; set; }
}
