using Kash.Application.Interfaces;
using Kash.Shared.Application.Dtos;
using MediatR;
using SergioIzq.Application.Kernel.Services;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;

namespace Kash.Application.Features.MovimientosExtra;

internal static class ReglasMovimientoExtra
{
    public const int EtiquetasMaxLength = 300;
    public const int EtiquetaMaxLength = 40;
    public const string ContenedorTickets = "tickets";

    public static bool TipoValido(string tipo) => tipo is "gasto" or "ingreso";

    /// <summary>Normaliza "Viaje,  reforma ,viaje" → "viaje,reforma" (minúsculas, sin vacíos ni repetidas).</summary>
    public static Result<string?> NormalizarEtiquetas(string? etiquetas)
    {
        if (string.IsNullOrWhiteSpace(etiquetas)) return Result.Success<string?>(null);

        var lista = etiquetas
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.ToLowerInvariant())
            .Distinct()
            .ToList();

        if (lista.Any(e => e.Length > EtiquetaMaxLength))
            return Result.Failure<string?>(Error.Validation($"Cada etiqueta puede tener como máximo {EtiquetaMaxLength} caracteres."));

        var unidas = string.Join(',', lista);
        if (unidas.Length > EtiquetasMaxLength)
            return Result.Failure<string?>(Error.Validation("Demasiadas etiquetas para un solo movimiento."));

        return Result.Success<string?>(unidas.Length == 0 ? null : unidas);
    }
}

// ---------- Consultas ----------

public sealed record GetMovimientosExtraQuery(string Tipo) : IRequest<Result<IReadOnlyList<MovimientoExtraDto>>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class GetMovimientosExtraQueryHandler : IRequestHandler<GetMovimientosExtraQuery, Result<IReadOnlyList<MovimientoExtraDto>>>
{
    private readonly IMovimientoExtraRepository _repository;

    public GetMovimientosExtraQueryHandler(IMovimientoExtraRepository repository) => _repository = repository;

    public async Task<Result<IReadOnlyList<MovimientoExtraDto>>> Handle(GetMovimientosExtraQuery request, CancellationToken cancellationToken)
    {
        if (!ReglasMovimientoExtra.TipoValido(request.Tipo))
            return Result.Failure<IReadOnlyList<MovimientoExtraDto>>(Error.Validation("El tipo debe ser 'gasto' o 'ingreso'."));

        return Result.Success(await _repository.GetByUsuarioAsync(request.UsuarioId, request.Tipo, cancellationToken));
    }
}

public sealed record GetSaldosPersonasQuery : IRequest<Result<IReadOnlyList<SaldoPersonaDto>>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class GetSaldosPersonasQueryHandler : IRequestHandler<GetSaldosPersonasQuery, Result<IReadOnlyList<SaldoPersonaDto>>>
{
    private readonly IMovimientoExtraRepository _repository;

    public GetSaldosPersonasQueryHandler(IMovimientoExtraRepository repository) => _repository = repository;

    public async Task<Result<IReadOnlyList<SaldoPersonaDto>>> Handle(GetSaldosPersonasQuery request, CancellationToken cancellationToken)
        => Result.Success(await _repository.GetSaldosPersonasAsync(request.UsuarioId, cancellationToken));
}

public sealed record GetEtiquetasResumenQuery : IRequest<Result<IReadOnlyList<EtiquetaResumenDto>>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class GetEtiquetasResumenQueryHandler : IRequestHandler<GetEtiquetasResumenQuery, Result<IReadOnlyList<EtiquetaResumenDto>>>
{
    private readonly IMovimientoExtraRepository _repository;

    public GetEtiquetasResumenQueryHandler(IMovimientoExtraRepository repository) => _repository = repository;

    /// <summary>Las etiquetas se guardan separadas por coma: se reparten y suman en memoria.</summary>
    public async Task<Result<IReadOnlyList<EtiquetaResumenDto>>> Handle(GetEtiquetasResumenQuery request, CancellationToken cancellationToken)
    {
        var filas = await _repository.GetEtiquetasGastosAsync(request.UsuarioId, cancellationToken);
        var resumen = filas
            .SelectMany(f => f.Etiquetas.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(etiqueta => (Etiqueta: etiqueta, f.Importe)))
            .GroupBy(x => x.Etiqueta)
            .Select(g => new EtiquetaResumenDto { Etiqueta = g.Key, Total = g.Sum(x => x.Importe), NumeroGastos = g.Count() })
            .OrderByDescending(e => e.Total)
            .ToList();
        return Result.Success<IReadOnlyList<EtiquetaResumenDto>>(resumen);
    }
}

// ---------- Comandos ----------

public sealed record GuardarMovimientoExtraCommand(string Tipo, Guid MovimientoId, string? Etiquetas, Guid? PersonaId, decimal? ImportePersona) : IRequest<Result<bool>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class GuardarMovimientoExtraCommandHandler : IRequestHandler<GuardarMovimientoExtraCommand, Result<bool>>
{
    private readonly IMovimientoExtraRepository _repository;

    public GuardarMovimientoExtraCommandHandler(IMovimientoExtraRepository repository) => _repository = repository;

    public async Task<Result<bool>> Handle(GuardarMovimientoExtraCommand request, CancellationToken cancellationToken)
    {
        if (!ReglasMovimientoExtra.TipoValido(request.Tipo))
            return Result.Failure<bool>(Error.Validation("El tipo debe ser 'gasto' o 'ingreso'."));

        var etiquetas = ReglasMovimientoExtra.NormalizarEtiquetas(request.Etiquetas);
        if (etiquetas.IsFailure) return Result.Failure<bool>(etiquetas.Error);

        // Sin persona o con importe nulo no hay parte compartida.
        var compartido = request.PersonaId.HasValue && request.ImportePersona is > 0;
        if (request.ImportePersona is < 0)
            return Result.Failure<bool>(Error.Validation("La parte de la persona no puede ser negativa."));

        var ok = await _repository.GuardarAsync(
            request.UsuarioId,
            request.Tipo,
            request.MovimientoId,
            etiquetas.Value,
            compartido ? request.PersonaId : null,
            compartido ? decimal.Round(request.ImportePersona!.Value, 2) : null,
            cancellationToken);

        return ok
            ? Result.Success(true)
            : Result.Failure<bool>(Error.Validation("No se pudo actualizar el movimiento; puede no existir o ya haberse liquidado."));
    }
}

public sealed record SubirTicketCommand(string Tipo, Guid MovimientoId, Stream Archivo, string NombreArchivo, string ContentType) : IRequest<Result<string>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class SubirTicketCommandHandler : IRequestHandler<SubirTicketCommand, Result<string>>
{
    private readonly IMovimientoExtraRepository _repository;
    private readonly IFileStorageService _fileStorage;

    public SubirTicketCommandHandler(IMovimientoExtraRepository repository, IFileStorageService fileStorage)
    {
        _repository = repository;
        _fileStorage = fileStorage;
    }

    public async Task<Result<string>> Handle(SubirTicketCommand request, CancellationToken cancellationToken)
    {
        if (!ReglasMovimientoExtra.TipoValido(request.Tipo))
            return Result.Failure<string>(Error.Validation("El tipo debe ser 'gasto' o 'ingreso'."));

        var anterior = await _repository.GetAsync(request.UsuarioId, request.Tipo, request.MovimientoId, cancellationToken);

        var url = await _fileStorage.SaveFileAsync(request.Archivo, request.NombreArchivo, request.ContentType, ReglasMovimientoExtra.ContenedorTickets);

        if (!await _repository.GuardarAdjuntoAsync(request.UsuarioId, request.Tipo, request.MovimientoId, url, cancellationToken))
        {
            // El movimiento no es del usuario: no dejar el archivo huérfano.
            await _fileStorage.DeleteFileAsync(url, ReglasMovimientoExtra.ContenedorTickets);
            return Result.Failure<string>(Error.NotFound("Movimiento no encontrado."));
        }

        if (!string.IsNullOrEmpty(anterior?.AdjuntoUrl))
        {
            await _fileStorage.DeleteFileAsync(anterior.AdjuntoUrl, ReglasMovimientoExtra.ContenedorTickets);
        }

        return Result.Success(url);
    }
}

public sealed record LiquidarPersonaCommand(Guid PersonaId) : IRequest<Result<int>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class LiquidarPersonaCommandHandler : IRequestHandler<LiquidarPersonaCommand, Result<int>>
{
    private readonly IMovimientoExtraRepository _repository;
    private readonly ICacheService _cacheService;

    public LiquidarPersonaCommandHandler(IMovimientoExtraRepository repository, ICacheService cacheService)
    {
        _repository = repository;
        _cacheService = cacheService;
    }

    public async Task<Result<int>> Handle(LiquidarPersonaCommand request, CancellationToken cancellationToken)
    {
        var gastosLiquidados = await _repository.LiquidarPersonaAsync(request.UsuarioId, request.PersonaId, cancellationToken);
        if (gastosLiquidados > 0)
        {
            await _cacheService.RemoveAsync(Kash.Application.Features.Ingresos.Queries.Habituales.GetHabitualesIngresosQueryHandler.CacheKey(request.UsuarioId));
        }

        return Result.Success(gastosLiquidados);
    }
}
