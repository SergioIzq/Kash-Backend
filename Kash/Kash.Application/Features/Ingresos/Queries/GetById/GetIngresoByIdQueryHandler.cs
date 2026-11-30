using Kash.Domain;
using Kash.Shared.Application.Dtos;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;

namespace Kash.Application.Features.Ingresos.Queries;

/// <summary>
/// No usa GetByIdQueryHandler del kernel porque este no comprueba el usuario.
/// </summary>
public sealed class GetIngresoByIdQueryHandler : IRequestHandler<GetIngresoByIdQuery, Result<IngresoDto>>
{
    private readonly IReadRepository<Ingreso, IngresoDto, IngresoId> _repository;

    public GetIngresoByIdQueryHandler(IReadRepository<Ingreso, IngresoDto, IngresoId> repository) => _repository = repository;

    public async Task<Result<IngresoDto>> Handle(GetIngresoByIdQuery query, CancellationToken cancellationToken)
    {
        var dto = await _repository.GetReadModelByIdAsync(query.Id, cancellationToken);

        // Mismo 404 si no existe o es de otro usuario: no se revela cuál.
        return dto is not null && dto.UsuarioId == query.UsuarioId
            ? Result.Success(dto)
            : Result.Failure<IngresoDto>(Error.NotFound($"No se encontró el ingreso con ID '{query.Id}'."));
    }
}
