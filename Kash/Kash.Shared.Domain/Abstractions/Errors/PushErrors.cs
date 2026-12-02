using SergioIzq.Domain.Kernel.Abstractions.Enums;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Domain.Errors;

public static class PushErrors
{
    /// <summary>Faltan las claves VAPID (Kash:WebPush). El controlador lo devuelve como 503.</summary>
    public static readonly Error NoConfigurado = new(
        "Push.NoConfigurado", "Notificaciones no disponibles",
        "Las notificaciones push no están configuradas en el servidor.", ErrorType.Failure);

    public static readonly Error SuscripcionNoValida = new(
        "Push.SuscripcionNoValida", "Suscripción no válida",
        "El navegador no envió una suscripción push válida.", ErrorType.Validation);

    public static readonly Error SinDispositivos = new(
        "Push.SinDispositivos", "Sin dispositivos",
        "No hay ningún dispositivo con las notificaciones activadas.", ErrorType.Validation);
}
