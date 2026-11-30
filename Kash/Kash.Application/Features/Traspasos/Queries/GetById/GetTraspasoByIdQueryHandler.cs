using Kash.Domain;
using Kash.Shared.Application.Dtos;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;

namespace Kash.Application.Features.Traspasos.Queries;

/// <summary>
/// No usa GetByIdQueryHandler del kernel porque este no comprueba el usuario.
/// </summary>
public sealed class GetTraspasoByIdQueryHandler : IRequestHandler<GetTraspasoByIdQuery, Result<TraspasoDto>>
{
    private readonly IReadRepository<Traspaso, TraspasoDto, TraspasoId> _repository;

    public GetTraspasoByIdQueryHandler(IReadRepository<Traspaso, TraspasoDto, TraspasoId> repository) => _repository = repository;

    public async Task<Result<TraspasoDto>> Handle(GetTraspasoByIdQuery query, CancellationToken cancellationToken)
    {
        var dto = await _repository.GetReadModelByIdAsync(query.Id, cancellationToken);

        // Mismo 404 si no existe o es de otro usuario: no se revela cuál.
        return dto is not null && dto.UsuarioId == query.UsuarioId
            ? Result.Success(dto)
            : Result.Failure<TraspasoDto>(Error.NotFound($"No se encontró el traspaso con ID '{query.Id}'."));
    }
}
