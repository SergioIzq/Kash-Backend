using SergioIzq.Domain.Kernel.Abstractions.Enums;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Domain.Errors;

public static class BancaErrors
{
    public static Error CredencialesNoValidas(string motivo) => new(
        "Banca.CredencialesNoValidas", "Credenciales no válidas", motivo, ErrorType.Validation);

    public static readonly Error NoConfigurada = new(
        "Banca.NoConfigurada", "Banca sin configurar",
        "Primero sube el Application ID y la clave privada de tu aplicación de Enable Banking.", ErrorType.Validation);

    public static readonly Error EstadoNoValido = new(
        "Banca.EstadoNoValido", "Autorización no válida",
        "La autorización del banco no es válida o ha caducado. Vuelve a conectar el banco.", ErrorType.Validation);

    public static readonly Error BancoNoDisponible = new(
        "Banca.BancoNoDisponible", "Banco no disponible", "Ese banco no está disponible en Enable Banking.", ErrorType.Validation);

    /// <summary>El controlador lo devuelve como 429 (el kernel no mapea TooManyRequests).</summary>
    public static readonly Error SincronizacionReciente = new(
        "Banca.SincronizacionReciente", "Sincronización reciente",
        "Esta conexión se ha sincronizado hace menos de 6 horas. Tu banco solo permite unas pocas lecturas al día.",
        ErrorType.TooManyRequests);

    /// <summary>El banco agotó su límite diario de accesos. El controlador lo devuelve como 429.</summary>
    public static readonly Error LimiteBancoAlcanzado = new(
        "Banca.LimiteBancoAlcanzado", "Límite del banco alcanzado",
        "Tu banco ha alcanzado el límite diario de consultas. Podrás volver a sincronizar mañana.", ErrorType.TooManyRequests);

    public static readonly Error SincronizacionNoDisponible = new(
        "Banca.SincronizacionNoDisponible", "Sincronización no disponible",
        "No se pudo poner la sincronización en cola. Inténtalo de nuevo más tarde.", ErrorType.Failure);

    public static readonly Error NoEsTraspaso = new(
        "Banca.NoEsTraspaso", "No es un traspaso",
        "Un traspaso necesita una salida y una entrada del mismo importe en dos cuentas distintas.", ErrorType.Validation);

    public static readonly Error SinSaldoBanco = new(
        "Banca.SinSaldoBanco", "Sin saldo del banco",
        "Vincula la cuenta a una de Kash y sincroniza para conocer su saldo en el banco.", ErrorType.Validation);

    public static readonly Error ConexionCaducada = new(
        "Banca.ConexionCaducada", "Conexión caducada",
        "El consentimiento con el banco ha caducado. Vuelve a conectar el banco.", ErrorType.Validation);

    /// <summary>El controlador lo devuelve como 502: el fallo es del banco o de Enable Banking, no de Kash.</summary>
    public static Error ErrorBanco(string motivo) => new(
        "Banca.ErrorBanco", "Error del banco", motivo, ErrorType.Failure);

    public static readonly Error ProgramadoNoEncaja = new(
        "Banca.ProgramadoNoEncaja", "No encaja con el programado",
        "Ese programado ya no espera este movimiento (puede que ya se haya cumplido). Revisa la bandeja.", ErrorType.Validation);

    public static readonly Error NoEsCandidato = new(
        "Banca.NoEsCandidato", "No se puede enlazar",
        "Ese movimiento del banco no es de la misma cuenta y tipo, o su fecha o importe son demasiado distintos.", ErrorType.Validation);

    public static readonly Error YaConfirmado = new(
        "Banca.YaConfirmado", "Ya está confirmado",
        "Este movimiento ya está enlazado con uno del banco.", ErrorType.Conflict);

    public static readonly Error DuplicadoSinResolver = new(
        "Banca.DuplicadoSinResolver", "Está duplicado",
        "Ese movimiento del banco ya está enlazado con otro de Kash. Elige cuál de los dos quieres conservar.", ErrorType.Conflict);

    public static readonly Error NoEncontrado = new(
        "General.NotFound", "No encontrado", "No existe o no es tuyo.", ErrorType.NotFound);
}
