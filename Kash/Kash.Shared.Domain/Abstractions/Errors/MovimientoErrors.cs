using SergioIzq.Domain.Kernel.Abstractions.Enums;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Domain.Errors;

public static class MovimientoErrors
{
    /// <summary>404 genérico: no revela si el id no existe, es de otro usuario o no está eliminado.</summary>
    public static readonly Error NoRestaurable = Error.NotFound("El movimiento no existe o no está en la papelera.");

    public static readonly Error RestauracionNoPosible = new(
        "Movimiento.RestauracionNoPosible",
        "Restauración no posible",
        "Ha pasado el plazo para deshacer la eliminación de este movimiento.",
        ErrorType.Conflict);
}
