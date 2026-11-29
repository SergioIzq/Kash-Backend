using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Kash.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kash.Domain;

/// <summary>
/// Límite de gasto mensual que el usuario fija para una categoría (uno por categoría).
/// Lo gastado en el mes no se guarda aquí: se calcula a partir de los gastos.
/// </summary>
[Table("presupuestos_categoria")]
public sealed class PresupuestoCategoria : AbsEntity<PresupuestoCategoriaId>
{
    public const decimal ImporteMaximo = 999_999_999m;

    // Constructor privado sin parámetros para EF Core
    private PresupuestoCategoria() : base(PresupuestoCategoriaId.Create(Guid.NewGuid()).Value)
    {
    }

    private PresupuestoCategoria(PresupuestoCategoriaId id, CategoriaId categoriaId, decimal importeMensual, UsuarioId usuarioId) : base(id)
    {
        CategoriaId = categoriaId;
        ImporteMensual = importeMensual;
        UsuarioId = usuarioId;
    }

    public CategoriaId CategoriaId { get; private set; }
    public decimal ImporteMensual { get; private set; }
    public UsuarioId UsuarioId { get; private set; }

    public static Result<PresupuestoCategoria> Create(CategoriaId categoriaId, decimal importeMensual, UsuarioId usuarioId)
    {
        var validation = ValidarImporte(importeMensual);
        if (validation.IsFailure)
        {
            return Result.Failure<PresupuestoCategoria>(validation.Error);
        }

        return Result.Success(new PresupuestoCategoria(
            PresupuestoCategoriaId.Create(Guid.NewGuid()).Value,
            categoriaId,
            decimal.Round(importeMensual, 2),
            usuarioId));
    }

    public Result ActualizarImporte(decimal importeMensual)
    {
        var validation = ValidarImporte(importeMensual);
        if (validation.IsFailure)
        {
            return validation;
        }

        ImporteMensual = decimal.Round(importeMensual, 2);
        return Result.Success();
    }

    private static Result ValidarImporte(decimal importeMensual)
    {
        if (importeMensual <= 0)
        {
            return Result.Failure(Error.Validation("El presupuesto mensual debe ser mayor que cero."));
        }

        if (importeMensual > ImporteMaximo)
        {
            return Result.Failure(Error.Validation("El presupuesto mensual es demasiado alto."));
        }

        return Result.Success();
    }
}
