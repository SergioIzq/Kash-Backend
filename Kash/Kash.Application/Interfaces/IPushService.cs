using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Application.Interfaces;

/// <summary>Datos de la PushSubscription del navegador (endpoint y claves de cifrado).</summary>
public sealed record PushSuscripcionDatos(string Endpoint, string P256dh, string Auth);

/// <summary>Tipos de aviso que el usuario puede activar o desactivar por separado.</summary>
public enum TipoAvisoPush
{
    /// <summary>Siempre se envía (p. ej. la notificación de prueba).</summary>
    General,
    Banco,
    Presupuesto,
    Programados,
    Resumen
}

/// <summary>
/// Notificación para el usuario. <paramref name="Url"/> es la ruta de la app que se abre al pulsarla;
/// <paramref name="Tag"/> agrupa avisos del mismo tipo para que uno nuevo sustituya al anterior en lugar de apilarse.
/// Los textos no llevan importes: se ven en la pantalla de bloqueo.
/// </summary>
public sealed record NotificacionPush(string Titulo, string Cuerpo, string Url, string? Tag = null, TipoAvisoPush Tipo = TipoAvisoPush.General);

/// <summary>Preferencias de avisos push del usuario (para todos sus dispositivos).</summary>
public sealed record PreferenciasPush(bool Banco, bool Presupuesto, bool Programados, bool Resumen);

/// <summary>
/// Notificaciones Web Push (VAPID). Funciona en Android y en iPhone con la app instalada (iOS 16.4+).
/// Si el servidor no tiene claves configuradas, no envía nada y <see cref="ClavePublica"/> es null.
/// </summary>
public interface IPushService
{
    /// <summary>Clave pública VAPID que el navegador necesita para suscribirse; null si push no está configurado.</summary>
    string? ClavePublica { get; }

    Task<Result> SuscribirAsync(Guid usuarioId, PushSuscripcionDatos datos, string? userAgent, CancellationToken ct = default);

    Task<Result> DesuscribirAsync(Guid usuarioId, string endpoint, CancellationToken ct = default);

    /// <summary>
    /// Envía a todos los dispositivos del usuario si tiene activado ese tipo de aviso. Nunca lanza: los fallos se
    /// registran y las suscripciones caducadas se borran. Devuelve a cuántos dispositivos llegó.
    /// </summary>
    Task<int> EnviarAsync(Guid usuarioId, NotificacionPush notificacion, CancellationToken ct = default);

    /// <summary>
    /// Como <see cref="EnviarAsync"/>, pero solo la primera vez para esa <paramref name="clave"/> (p. ej. un umbral de
    /// presupuesto en un mes). Si el usuario tiene el aviso desactivado tampoco se marca, por si lo activa después.
    /// </summary>
    Task<int> EnviarUnaVezAsync(Guid usuarioId, string clave, NotificacionPush notificacion, CancellationToken ct = default);

    /// <summary>Notificación de prueba para comprobar desde la app que llegan.</summary>
    Task<Result> EnviarPruebaAsync(Guid usuarioId, CancellationToken ct = default);

    Task<PreferenciasPush> GetPreferenciasAsync(Guid usuarioId, CancellationToken ct = default);

    Task<Result> GuardarPreferenciasAsync(Guid usuarioId, PreferenciasPush preferencias, CancellationToken ct = default);
}

/// <summary>Avisos push programados (jobs de Hangfire): presupuestos, programados de mañana y resumen mensual.</summary>
public interface IAvisosPushService
{
    /// <summary>Cada hora: avisa al pasar el 80 % y el 100 % de un presupuesto mensual (una vez por umbral y mes).</summary>
    Task RevisarPresupuestosAsync(CancellationToken ct = default);

    /// <summary>Cada tarde: los gastos e ingresos programados que se ejecutan mañana.</summary>
    Task AvisarProgramadosDeMananaAsync(CancellationToken ct = default);

    /// <summary>El día 1 por la mañana: aviso de que el resumen del mes anterior está listo.</summary>
    Task EnviarResumenMensualAsync(CancellationToken ct = default);

    /// <summary>
    /// Un programado agotó los reintentos de Hangfire y el movimiento no se registró: se avisa a su dueño.
    /// <paramref name="recurringJobId"/> es el id del job recurrente (si no es de un programado, no hace nada).
    /// </summary>
    Task AvisarProgramadoFallidoAsync(string recurringJobId, CancellationToken ct = default);
}
