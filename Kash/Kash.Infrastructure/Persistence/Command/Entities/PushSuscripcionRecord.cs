namespace Kash.Infrastructure.Persistence.Command.Entities;

/// <summary>
/// Suscripción Web Push de un dispositivo (móvil o navegador) de un usuario: cada uno tiene la suya.
/// El endpoint es del servicio push del navegador (FCM, Apple, Mozilla…) y caduca si el usuario revoca el permiso.
/// </summary>
public sealed class PushSuscripcionRecord
{
    public Guid Id { get; set; }
    public Guid UsuarioId { get; set; }
    public string Endpoint { get; set; } = null!;
    /// <summary>SHA-256 del endpoint en hex: índice único (el endpoint es demasiado largo para indexarlo en MySQL).</summary>
    public string EndpointHash { get; set; } = null!;
    public string P256dh { get; set; } = null!;
    public string Auth { get; set; } = null!;
    public string? UserAgent { get; set; }
    public DateTime FechaCreacion { get; set; }
    public DateTime? UltimoEnvio { get; set; }
}
