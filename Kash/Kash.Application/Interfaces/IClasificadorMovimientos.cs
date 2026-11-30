namespace Kash.Application.Interfaces;

/// <summary>
/// Categoría y concepto propuestos para una línea de extracto. Son nombres que ya existen en los datos del
/// usuario: nunca se inventan categorías. <see cref="Origen"/>: "historial", "proveedor" o "comercio".
/// </summary>
public sealed record ClasificacionSugerida(string CategoriaNombre, string ConceptoNombre, string? ProveedorNombre, string Origen);

/// <summary>Clasifica una línea de extracto; null si no hay una propuesta clara.</summary>
public delegate ClasificacionSugerida? ClasificarMovimiento(string descripcion, bool esGasto);

/// <summary>
/// Propone categoría y concepto para movimientos importados del banco, para no dejarlos en "Sin clasificar".
/// Las reglas de auto-categorización del usuario siguen teniendo prioridad (se aplican antes).
/// </summary>
public interface IClasificadorMovimientos
{
    /// <summary>
    /// Carga una vez los datos del usuario y devuelve la función que clasifica cada línea.
    /// Los valores por defecto del mapeo ("Importado del banco", "Sin clasificar") no cuentan como clasificación
    /// aprendida: si un movimiento anterior se quedó así, no se propaga. El concepto por defecto se usa
    /// cuando solo se reconoce la categoría.
    /// </summary>
    Task<ClasificarMovimiento> PrepararAsync(
        Guid usuarioId, string conceptoPorDefecto, IEnumerable<string> categoriasPorDefecto, CancellationToken cancellationToken = default);
}
