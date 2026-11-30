using Kash.Application.Features.Movimientos.Commands.Import;
using Kash.Application.Features.Movimientos.Commands.Import.Models;
using Kash.Application.Interfaces;
using Kash.Application.Interfaces.Repositories;

namespace Kash.Application.Features.Movimientos.Commands.Preview;

/// <summary>Una línea a proponer: el movimiento, su id para el cliente y la cuenta de Kash a la que irá.</summary>
public sealed record LineaPropuesta(string Id, MovimientoImportDto Movimiento, string CuentaNombre);

/// <summary>Valores cuando ni las reglas ni el clasificador proponen nada (los mismos que el mapeo del importador).</summary>
public sealed record ValoresPorDefecto(
    string CategoriaGastoNombre = "Sin clasificar",
    string CategoriaIngresoNombre = "Sin clasificar",
    string ConceptoNombre = "Importado del banco",
    string FormaPagoNombre = "Transferencia")
{
    public static ValoresPorDefecto De(ColumnMapping map)
        => new(map.CategoriaGastoNombre, map.CategoriaIngresoNombre, map.ConceptoNombre, map.FormaPagoNombre);
}

/// <summary>
/// Propone cómo crear cada línea (reglas del usuario → clasificador → valores por defecto) y marca los
/// duplicados (en la propia lista y en BD, por cuenta). Lo usan la previsualización de extractos y la
/// bandeja de movimientos del banco.
/// </summary>
public sealed class PropuestaMovimientos
{
    private readonly IMovimientoDuplicadoChecker _duplicadoChecker;
    private readonly IReglaCategorizacionReadRepository _reglaReadRepository;
    private readonly IClasificadorMovimientos _clasificador;

    public PropuestaMovimientos(
        IMovimientoDuplicadoChecker duplicadoChecker,
        IReglaCategorizacionReadRepository reglaReadRepository,
        IClasificadorMovimientos clasificador)
    {
        _duplicadoChecker = duplicadoChecker;
        _reglaReadRepository = reglaReadRepository;
        _clasificador = clasificador;
    }

    public async Task<List<MovimientoPreviewDto>> ProponerAsync(
        Guid usuarioId, IReadOnlyList<LineaPropuesta> lineas, ValoresPorDefecto porDefecto, CancellationToken cancellationToken)
    {
        if (lineas.Count == 0) return [];

        // Reglas y clasificador se cargan una sola vez por petición.
        var reglas = (await _reglaReadRepository.GetActivasOrdenadasAsync(usuarioId, cancellationToken)).ToList();
        var clasificar = await _clasificador.PrepararAsync(
            usuarioId, porDefecto.ConceptoNombre, [porDefecto.CategoriaGastoNombre, porDefecto.CategoriaIngresoNombre], cancellationToken);

        // Duplicados en BD: una query por cuenta con todo su rango de fechas (no una por fila).
        var clavesPorCuenta = new Dictionary<string, HashSet<string>>();
        foreach (var cuenta in lineas.GroupBy(l => l.CuentaNombre))
        {
            clavesPorCuenta[cuenta.Key] = await _duplicadoChecker.CargarClavesExistentesAsync(
                usuarioId, cuenta.Key, cuenta.Min(l => l.Movimiento.Fecha), cuenta.Max(l => l.Movimiento.Fecha), cancellationToken);
        }

        var vistos = new HashSet<string>();
        var propuestas = new List<MovimientoPreviewDto>(lineas.Count);
        foreach (var (id, mov, cuentaNombre) in lineas)
        {
            var esGasto = mov.Tipo == TipoMovimiento.Gasto;
            var tipoStr = esGasto ? "gasto" : "ingreso";

            var clave = MovimientoDedupKey.Construir(esGasto, mov.Fecha, mov.Importe, mov.Descripcion);
            var duplicado = !vistos.Add($"{cuentaNombre}|{clave}") || clavesPorCuenta[cuentaNombre].Contains(clave);

            var regla = ReglaCategorizacionMatcher.Encontrar(reglas, mov.Descripcion, tipoStr);
            var sugerencia = regla is null ? clasificar(mov.Descripcion, esGasto) : null;

            propuestas.Add(new MovimientoPreviewDto(
                Id: id,
                Fecha: mov.Fecha,
                Descripcion: mov.Descripcion,
                Importe: mov.Importe,
                Tipo: tipoStr,
                CuentaNombre: cuentaNombre,
                CategoriaNombre: regla?.CategoriaNombre ?? sugerencia?.CategoriaNombre
                    ?? (esGasto ? porDefecto.CategoriaGastoNombre : porDefecto.CategoriaIngresoNombre),
                ConceptoNombre: regla?.ConceptoNombre ?? sugerencia?.ConceptoNombre ?? porDefecto.ConceptoNombre,
                FormaPagoNombre: regla?.FormaPagoNombre ?? porDefecto.FormaPagoNombre,
                ProveedorNombre: esGasto ? regla?.ProveedorNombre ?? sugerencia?.ProveedorNombre : null,
                EsDuplicado: duplicado,
                ReglaAplicada: regla is not null,
                ReglaPatron: regla?.Patron,
                SugerenciaOrigen: sugerencia?.Origen));
        }

        return propuestas;
    }
}
