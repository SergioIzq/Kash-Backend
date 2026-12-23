using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Queries;
using SergioIzq.Application.Kernel.Services;
using Kash.Shared.Application.Dtos;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Features.Personas.Queries;

/// <summary>
/// Devuelve una persona por su id.
/// </summary>
public sealed class GetPersonaByIdQueryHandler
    : GetByIdQueryHandler<Persona, PersonaId, PersonaDto, GetPersonaByIdQuery>
{
    public GetPersonaByIdQueryHandler(
        ICacheService cacheService,
        IReadRepository<Persona, PersonaDto, PersonaId> readOnlyRepository
        )
        : base(readOnlyRepository, cacheService)
    {
    }
}
