using Kash.Application.Interfaces;
using Kash.Shared.Application.Dtos;
using MediatR;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Application.Features.ObjetivosAhorro;

internal static class ReglasObjetivo
{
    public const int NombreMaxLength = 100;

    public static Error? Validar(string nombre, decimal importeObjetivo, decimal importeAhorrado)
    {
        if (string.IsNullOrWhiteSpace(nombre)) return Error.Validation("El nombre del objetivo es obligatorio.");
        if (nombre.Trim().Length > NombreMaxLength) return Error.Validation($"El nombre no puede exceder los {NombreMaxLength} caracteres.");
        if (importeObjetivo <= 0) return Error.Validation("El importe objetivo debe ser mayor que cero.");
        if (importeAhorrado < 0) return Error.Validation("El importe ahorrado no puede ser negativo.");
        return null;
    }
}

public sealed record GetObjetivosAhorroQuery : IRequest<Result<IReadOnlyList<ObjetivoAhorroDto>>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class GetObjetivosAhorroQueryHandler : IRequestHandler<GetObjetivosAhorroQuery, Result<IReadOnlyList<ObjetivoAhorroDto>>>
{
    private readonly IObjetivoAhorroRepository _repository;

    public GetObjetivosAhorroQueryHandler(IObjetivoAhorroRepository repository) => _repository = repository;

    public async Task<Result<IReadOnlyList<ObjetivoAhorroDto>>> Handle(GetObjetivosAhorroQuery request, CancellationToken cancellationToken)
        => Result.Success(await _repository.GetByUsuarioAsync(request.UsuarioId, cancellationToken));
}

public sealed record CrearObjetivoAhorroCommand(string Nombre, decimal ImporteObjetivo, decimal ImporteAhorrado, DateTime? FechaLimite, Guid? CuentaId = null) : IRequest<Result<Guid>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class CrearObjetivoAhorroCommandHandler : IRequestHandler<CrearObjetivoAhorroCommand, Result<Guid>>
{
    private readonly IObjetivoAhorroRepository _repository;

    public CrearObjetivoAhorroCommandHandler(IObjetivoAhorroRepository repository) => _repository = repository;

    public async Task<Result<Guid>> Handle(CrearObjetivoAhorroCommand request, CancellationToken cancellationToken)
    {
        var error = ReglasObjetivo.Validar(request.Nombre, request.ImporteObjetivo, request.ImporteAhorrado);
        if (error is not null) return Result.Failure<Guid>(error);

        var id = await _repository.CrearAsync(request.UsuarioId, request.Nombre.Trim(), request.ImporteObjetivo, request.ImporteAhorrado, request.FechaLimite?.Date, request.CuentaId, cancellationToken);
        return Result.Success(id);
    }
}

public sealed record ActualizarObjetivoAhorroCommand(Guid Id, string Nombre, decimal ImporteObjetivo, decimal ImporteAhorrado, DateTime? FechaLimite, Guid? CuentaId = null) : IRequest<Result<bool>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class ActualizarObjetivoAhorroCommandHandler : IRequestHandler<ActualizarObjetivoAhorroCommand, Result<bool>>
{
    private readonly IObjetivoAhorroRepository _repository;

    public ActualizarObjetivoAhorroCommandHandler(IObjetivoAhorroRepository repository) => _repository = repository;

    public async Task<Result<bool>> Handle(ActualizarObjetivoAhorroCommand request, CancellationToken cancellationToken)
    {
        var error = ReglasObjetivo.Validar(request.Nombre, request.ImporteObjetivo, request.ImporteAhorrado);
        if (error is not null) return Result.Failure<bool>(error);

        var ok = await _repository.ActualizarAsync(request.UsuarioId, request.Id, request.Nombre.Trim(), request.ImporteObjetivo, request.ImporteAhorrado, request.FechaLimite?.Date, request.CuentaId, cancellationToken);
        return ok ? Result.Success(true) : Result.Failure<bool>(Error.NotFound("Objetivo no encontrado."));
    }
}

public sealed record AportarObjetivoAhorroCommand(Guid Id, decimal Importe) : IRequest<Result<bool>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class AportarObjetivoAhorroCommandHandler : IRequestHandler<AportarObjetivoAhorroCommand, Result<bool>>
{
    private readonly IObjetivoAhorroRepository _repository;

    public AportarObjetivoAhorroCommandHandler(IObjetivoAhorroRepository repository) => _repository = repository;

    public async Task<Result<bool>> Handle(AportarObjetivoAhorroCommand request, CancellationToken cancellationToken)
    {
        if (request.Importe == 0) return Result.Failure<bool>(Error.Validation("El importe de la aportación no puede ser cero."));

        var ok = await _repository.AportarAsync(request.UsuarioId, request.Id, decimal.Round(request.Importe, 2), cancellationToken);
        return ok ? Result.Success(true) : Result.Failure<bool>(Error.NotFound("Objetivo no encontrado."));
    }
}

public sealed record EliminarObjetivoAhorroCommand(Guid Id) : IRequest<Result<bool>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class EliminarObjetivoAhorroCommandHandler : IRequestHandler<EliminarObjetivoAhorroCommand, Result<bool>>
{
    private readonly IObjetivoAhorroRepository _repository;

    public EliminarObjetivoAhorroCommandHandler(IObjetivoAhorroRepository repository) => _repository = repository;

    public async Task<Result<bool>> Handle(EliminarObjetivoAhorroCommand request, CancellationToken cancellationToken)
    {
        var ok = await _repository.EliminarAsync(request.UsuarioId, request.Id, cancellationToken);
        return ok ? Result.Success(true) : Result.Failure<bool>(Error.NotFound("Objetivo no encontrado."));
    }
}
