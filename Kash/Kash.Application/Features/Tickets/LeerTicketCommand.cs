using System.Globalization;
using System.Text.RegularExpressions;
using Kash.Application.Interfaces;
using Kash.Domain.Errors;
using Kash.Shared.Application.Dtos;
using MediatR;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Application.Features.Tickets;

/// <summary>
/// Lee importe, fecha y proveedor de un ticket para prerrellenar un gasto. No guarda el archivo.
/// </summary>
public sealed record LeerTicketCommand(Stream Archivo, string ContentType, long Tamano) : IRequest<Result<TicketLeido>>
{
    public Guid UsuarioId { get; init; }
}

public sealed class LeerTicketCommandHandler : IRequestHandler<LeerTicketCommand, Result<TicketLeido>>
{
    /// <summary>Límite del plan F0 de Document Intelligence.</summary>
    public const long TamanoMaximo = 4 * 1024 * 1024;

    private static readonly HashSet<string> TiposPermitidos = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg", "image/png", "image/heic", "image/webp", "application/pdf"
    };

    private static readonly CultureInfo Espanol = CultureInfo.GetCultureInfo("es-ES");

    private readonly ILectorTickets _lector;
    private readonly IProveedorCoincidencia _proveedores;
    private readonly ITicketSugerencias _sugerencias;

    public LeerTicketCommandHandler(ILectorTickets lector, IProveedorCoincidencia proveedores, ITicketSugerencias sugerencias)
    {
        _lector = lector;
        _proveedores = proveedores;
        _sugerencias = sugerencias;
    }

    public async Task<Result<TicketLeido>> Handle(LeerTicketCommand request, CancellationToken cancellationToken)
    {
        if (request.Tamano is <= 0 or > TamanoMaximo || !TiposPermitidos.Contains(request.ContentType))
            return Result.Failure<TicketLeido>(TicketErrors.ArchivoNoValido);

        var recibo = await _lector.LeerAsync(request.Archivo, cancellationToken);
        if (recibo is null)
            return Result.Failure<TicketLeido>(TicketErrors.LecturaNoDisponible);

        var nombre = LimpiarNombre(recibo.Comercio);
        var proveedorId = nombre is null ? null : await _proveedores.BuscarAsync(request.UsuarioId, nombre, cancellationToken);
        var fecha = recibo.Fecha > DateOnly.FromDateTime(DateTime.Today) ? null : recibo.Fecha;

        var ticket = new TicketLeido(
            recibo.Total,
            fecha,
            nombre,
            proveedorId,
            recibo.Total is null ? null : recibo.ConfianzaTotal);

        return Result.Success(await _sugerencias.CompletarAsync(request.UsuarioId, ticket, recibo.Texto, cancellationToken));
    }

    /// <summary>"  MERCADONA,   S.A. " → "Mercadona, S.A."; si trae minúsculas se respeta tal cual.</summary>
    internal static string? LimpiarNombre(string? nombre)
    {
        if (string.IsNullOrWhiteSpace(nombre)) return null;

        var limpio = Regex.Replace(nombre.Trim(), @"\s+", " ");
        return limpio.Any(char.IsLower) ? limpio : Espanol.TextInfo.ToTitleCase(limpio.ToLower(Espanol));
    }
}
