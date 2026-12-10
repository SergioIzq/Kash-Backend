using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Domain;

/// <summary>
/// Importe variable de un programado (gasto, ingreso o traspaso) en una cuenta vinculada al banco: el cargo real
/// encaja si la diferencia con el importe previsto no supera el margen. Sin importe variable tiene que coincidir.
/// </summary>
public static class ImporteProgramado
{
    public const decimal MargenPorDefecto = 20m;

    /// <summary>Margen que se guarda: null sin importe variable; el de por defecto si no se indica; error fuera de 1–100.</summary>
    public static Result<decimal?> Margen(bool importeVariable, decimal? margen)
    {
        if (!importeVariable) return Result.Success<decimal?>(null);
        var valor = margen ?? MargenPorDefecto;
        return valor is < 1 or > 100
            ? Result.Failure<decimal?>(Error.Validation("El margen del importe variable tiene que estar entre 1 y 100 %."))
            : Result.Success<decimal?>(valor);
    }
}
