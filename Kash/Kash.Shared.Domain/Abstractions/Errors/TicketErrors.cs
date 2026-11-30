using SergioIzq.Domain.Kernel.Abstractions.Enums;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Domain.Errors;

public static class TicketErrors
{
    public static readonly Error ArchivoNoValido = new(
        "Ticket.ArchivoNoValido",
        "Archivo no válido",
        "El ticket debe ser una imagen (JPEG, PNG, HEIC, WebP) o un PDF de 4 MB como máximo.",
        ErrorType.Validation);

    /// <summary>El controlador lo devuelve como 503 (el kernel no tiene ErrorType para ello).</summary>
    public static readonly Error LecturaNoDisponible = new(
        "Ticket.LecturaNoDisponible",
        "Lectura no disponible",
        "Ahora mismo no se puede leer el ticket. Rellena el gasto a mano.",
        ErrorType.Failure);
}
