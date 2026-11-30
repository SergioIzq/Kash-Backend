using Kash.Application.Interfaces;
using Kash.Shared.Application.Dtos;
using MediatR;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Application.Features.PresupuestosCategoria.Queries;

public sealed record GetPresupuestosCategoriaQuery : IRequest<Result<IReadOnlyList<PresupuestoCategoriaListadoDto>>>
{
    public Guid UsuarioId { get; init; }
}

/// <summary>
/// Sin caché: son pocas filas por usuario y deben reflejar al momento lo que acaba de editar.
/// </summary>
public sealed class GetPresupuestosCategoriaQueryHandler
    : IRequestHandler<GetPresupuestosCategoriaQuery, Result<IReadOnlyList<PresupuestoCategoriaListadoDto>>>
{
    private readonly IPresupuestoCategoriaRepository _repository;

    public GetPresupuestosCategoriaQueryHandler(IPresupuestoCategoriaRepository repository)
    {
        _repository = repository;
    }

    public async Task<Result<IReadOnlyList<PresupuestoCategoriaListadoDto>>> Handle(GetPresupuestosCategoriaQuery request, CancellationToken cancellationToken)
    {
        var presupuestos = await _repository.GetByUsuarioAsync(request.UsuarioId, cancellationToken);
        return Result.Success(presupuestos);
    }
}
