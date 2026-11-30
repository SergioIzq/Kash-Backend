namespace Kash.Shared.Application.Dtos;

/// <summary>
/// Datos leídos de un ticket para prerrellenar el alta de un gasto. Cualquier campo puede venir a null.
/// Concepto, categoría, forma de pago y cuenta son sugerencias (historial del usuario y texto del ticket).
/// </summary>
public sealed record TicketLeido(
    decimal? Importe,
    DateOnly? Fecha,
    string? ProveedorNombre,
    Guid? ProveedorId,
    double? Confianza)
{
    public Guid? ConceptoId { get; init; }
    public string? ConceptoNombre { get; init; }
    public Guid? CategoriaId { get; init; }
    public string? CategoriaNombre { get; init; }
    public Guid? FormaPagoId { get; init; }
    public string? FormaPagoNombre { get; init; }

    /// <summary>True si la forma de pago sale del texto del ticket (🧾); false si del historial (⚡) o no hay.</summary>
    public bool FormaPagoDelTicket { get; init; }
    public Guid? CuentaId { get; init; }
    public string? CuentaNombre { get; init; }
}
