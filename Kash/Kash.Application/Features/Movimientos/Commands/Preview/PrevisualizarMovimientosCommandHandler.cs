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
    private readonly IMovimientoDuplicadoChecker _duplicadoChecker;
    private readonly IReglaCategorizacionReadRepository _reglaReadRepository;
    private readonly IClasificadorMovimientos _clasificador;

    public PrevisualizarMovimientosCommandHandler(
        IUserContext userContext,
        GenericBankCsvParser csvParser,
        GenericBankPdfParser pdfParser,
        GenericBankExcelParser excelParser,
        IMovimientoDuplicadoChecker duplicadoChecker,
        IReglaCategorizacionReadRepository reglaReadRepository,
        IClasificadorMovimientos clasificador)
    {
        _userContext = userContext;
        _csvParser = csvParser;
        _pdfParser = pdfParser;
        _excelParser = excelParser;
        _duplicadoChecker = duplicadoChecker;
        _reglaReadRepository = reglaReadRepository;
        _clasificador = clasificador;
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

        // Reglas activas del usuario, ya ordenadas por prioridad: se cargan una sola vez por petición.
        var reglas = (await _reglaReadRepository.GetActivasOrdenadasAsync(usuarioId.Value, cancellationToken)).ToList();
        // Sin regla: historial, proveedores y comercios habituales, en vez de dejarlo en "Sin clasificar".
        var clasificar = await _clasificador.PrepararAsync(
            usuarioId.Value, map.ConceptoNombre, [map.CategoriaGastoNombre, map.CategoriaIngresoNombre], cancellationToken);

        // Deduplicación contra BD: una sola query con las claves del rango del fichero,
        // en vez de una consulta por fila (que hacía lenta la previsualización).
        var clavesExistentes = parse.Filas.Count > 0
            ? await _duplicadoChecker.CargarClavesExistentesAsync(
                usuarioId.Value, map.CuentaNombre,
                parse.Filas.Min(f => f.Fecha), parse.Filas.Max(f => f.Fecha), cancellationToken)
            : new HashSet<string>();

        var movimientos = new List<MovimientoPreviewDto>(parse.Filas.Count);
        var vistos = new HashSet<string>();
        var i = 0;

        foreach (var mov in parse.Filas)
        {
            var esGasto = mov.Tipo == TipoMovimiento.Gasto;
            var tipoStr = esGasto ? "gasto" : "ingreso";

            // Duplicado dentro del fichero o ya existente en BD (misma clave canónica).
            var clave = MovimientoDedupKey.Construir(esGasto, mov.Fecha, mov.Importe, mov.Descripcion);
            var duplicadoEnFichero = !vistos.Add(clave);
            var duplicadoEnBd = clavesExistentes.Contains(clave);

            // Auto-categorización por reglas: si alguna coincide, sustituye a los valores por defecto.
            var regla = ReglaCategorizacionMatcher.Encontrar(reglas, mov.Descripcion, tipoStr);
            var categoriaDefecto = esGasto ? map.CategoriaGastoNombre : map.CategoriaIngresoNombre;
            var sugerencia = regla is null ? clasificar(mov.Descripcion, esGasto) : null;

            movimientos.Add(new MovimientoPreviewDto(
                Id: i.ToString(),
                Fecha: mov.Fecha,
                Descripcion: mov.Descripcion,
                Importe: mov.Importe,
                Tipo: tipoStr,
                CuentaNombre: map.CuentaNombre,
                CategoriaNombre: regla?.CategoriaNombre ?? sugerencia?.CategoriaNombre ?? categoriaDefecto,
                ConceptoNombre: regla?.ConceptoNombre ?? sugerencia?.ConceptoNombre ?? map.ConceptoNombre,
                FormaPagoNombre: regla?.FormaPagoNombre ?? map.FormaPagoNombre,
                ProveedorNombre: esGasto ? regla?.ProveedorNombre ?? sugerencia?.ProveedorNombre : null,
                EsDuplicado: duplicadoEnFichero || duplicadoEnBd,
                ReglaAplicada: regla is not null,
                ReglaPatron: regla?.Patron,
                SugerenciaOrigen: sugerencia?.Origen));

            i++;
        }

        return Result.Success(new PreviewMovimientosResult(movimientos, parse.Errores));
    }
}
