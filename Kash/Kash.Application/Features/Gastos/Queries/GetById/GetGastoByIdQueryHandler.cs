using Kash.Domain;
using Kash.Shared.Application.Dtos;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;

namespace Kash.Application.Features.Gastos.Queries;

/// <summary>
/// No usa GetByIdQueryHandler del kernel porque este no comprueba el usuario.
/// </summary>
public sealed class GetGastoByIdQueryHandler : IRequestHandler<GetGastoByIdQuery, Result<GastoDto>>
{
    private readonly IReadRepository<Gasto, GastoDto, GastoId> _repository;

    public GetGastoByIdQueryHandler(IReadRepository<Gasto, GastoDto, GastoId> repository) => _repository = repository;

    public async Task<Result<GastoDto>> Handle(GetGastoByIdQuery query, CancellationToken cancellationToken)
    {
        var dto = await _repository.GetReadModelByIdAsync(query.Id, cancellationToken);

        // Mismo 404 si no existe o es de otro usuario: no se revela cuál.
        return dto is not null && dto.UsuarioId == query.UsuarioId
            ? Result.Success(dto)
            : Result.Failure<GastoDto>(Error.NotFound($"No se encontró el gasto con ID '{query.Id}'."));
    }
}
