namespace Kash.Application.Features.Movimientos.Commands.Import.Models;

/// <summary>Resultado del parseo del fichero: filas válidas y errores por línea.</summary>
public sealed record MovimientoParseResult(
    List<MovimientoImportDto> Filas,
    List<MovimientoImportError> Errores);

/// <summary>Resultado final de la importación tras crear los movimientos.</summary>
/// <remarks>GastoIds/IngresoIds permiten al cliente deshacer la importación borrando lo creado.</remarks>
public sealed record ImportarMovimientosResult(
    int GastosCreados,
    int IngresosCreados,
    int Duplicados,
    int Fallidos,
    List<MovimientoImportError> Errores,
    List<Guid>? GastoIds = null,
    List<Guid>? IngresoIds = null,
    /// <summary>Reglas que Kash ha creado solo al ver el mismo comercio clasificado igual varias veces.</summary>
    List<string>? ReglasCreadas = null);
