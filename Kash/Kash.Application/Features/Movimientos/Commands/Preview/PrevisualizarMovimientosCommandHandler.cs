using Kash.Application.Features.Movimientos.Commands.Import;
using Kash.Application.Features.Movimientos.Commands.Import.Models;
using Kash.Application.Features.Movimientos.Commands.Import.Parsers;
using Kash.Application.Interfaces;
using Kash.Application.Interfaces.Repositories;
using Kash.Shared.Application.Interfaces;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using MediatR;

namespace Kash.Application.Features.Movimientos.Commands.Preview;

/// <summary>
/// Genera la previsualización: parsea el fichero (CSV o PDF), aplica las reglas de
/// auto-categorización del usuario (o los valores por defecto del mapeo si ninguna coincide)
/// a cada línea, y marca los duplicados (dentro del fichero y en BD). No crea nada.
/// </summary>
public sealed class PrevisualizarMovimientosCommandHandler
    : IRequestHandler<PrevisualizarMovimientosCommand, Result<PreviewMovimientosResult>>
{
    private readonly IUserContext _userContext;
    private readonly GenericBankCsvParser _csvParser;
    private readonly GenericBankPdfParser _pdfParser;
    private readonly GenericBankExcelParser _excelParser;
    private readonly PropuestaMovimientos _propuesta;

    public PrevisualizarMovimientosCommandHandler(
        IUserContext userContext,
        GenericBankCsvParser csvParser,
        GenericBankPdfParser pdfParser,
        GenericBankExcelParser excelParser,
        PropuestaMovimientos propuesta)
    {
        _userContext = userContext;
        _csvParser = csvParser;
        _pdfParser = pdfParser;
        _excelParser = excelParser;
        _propuesta = propuesta;
    }

    public async Task<Result<PreviewMovimientosResult>> Handle(
        PrevisualizarMovimientosCommand request,
        CancellationToken cancellationToken)
    {
        var usuarioId = _userContext.UserId;
        if (usuarioId is null)
            return Result.Failure<PreviewMovimientosResult>(Error.Unauthorized("Usuario no autenticado."));

        var map = request.Mapping;

        var parse = ImportFileType.EsPdf(request.FileContent)
            ? await _pdfParser.ParseAsync(request.FileContent, map, cancellationToken)
            : ImportFileType.EsExcel(request.FileContent)
                ? await _excelParser.ParseAsync(request.FileContent, map, cancellationToken)
                : await _csvParser.ParseAsync(request.FileContent, map, cancellationToken);

        // Reglas → clasificador → valores por defecto, y duplicados: lo mismo que usa la bandeja del banco.
        var lineas = parse.Filas
            .Select((mov, i) => new LineaPropuesta(i.ToString(), mov, map.CuentaNombre))
            .ToList();
        var movimientos = await _propuesta.ProponerAsync(usuarioId.Value, lineas, ValoresPorDefecto.De(map), cancellationToken);

        return Result.Success(new PreviewMovimientosResult(movimientos, parse.Errores));
    }
}
