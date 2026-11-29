using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Kash.Shared.Domain.ValueObjects.Ids;

public readonly record struct PresupuestoCategoriaId : IGuidValueObject
{
    public Guid Value { get; init; }

    [Obsolete("No usar directamente. Utiliza PresupuestoCategoriaId.Create() para validación o PresupuestoCategoriaId.CreateFromDatabase() desde infraestructura.", error: true)]
    public PresupuestoCategoriaId()
    {
        Value = Guid.Empty;
    }

    public PresupuestoCategoriaId(Guid value)
    {
        Value = value;
    }

    public static Result<PresupuestoCategoriaId> Create(Guid value)
    {
        if (value == Guid.Empty)
        {
            return Result.Failure<PresupuestoCategoriaId>(Error.Validation("El ID del presupuesto no puede estar vacío."));
        }

        return Result.Success(new PresupuestoCategoriaId(value));
    }

    public static PresupuestoCategoriaId CreateFromDatabase(Guid value) => new(value);
}
