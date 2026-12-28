using SergioIzq.Domain.Kernel.Abstractions.Enums;
using SergioIzq.Domain.Kernel.Abstractions.Errors;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Domain.Errors;

public static class CuentaErrors
{
    public static Error NombreDuplicado(string nombre) => EntityErrors.DuplicateName("una cuenta", nombre);

    public static readonly Error ConMovimientos = new(
        "Cuenta.ConMovimientos", "La cuenta tiene movimientos",
        "No se puede eliminar la cuenta porque tiene movimientos.", ErrorType.Conflict);

    public static readonly Error ConProgramados = new(
        "Cuenta.ConProgramados", "La cuenta tiene movimientos programados",
        "No se puede eliminar la cuenta porque la usan movimientos programados, activos o no.", ErrorType.Conflict);

    public static readonly Error VinculadaAlBanco = new(
        "Cuenta.VinculadaAlBanco", "La cuenta está vinculada al banco",
        "No se puede eliminar la cuenta porque está vinculada a una cuenta del banco. Desvincúlala antes.", ErrorType.Conflict);
}
