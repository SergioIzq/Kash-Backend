using Kash.Shared.Application.Dtos;

namespace Kash.Application.Interfaces;

/// <summary>
/// Campos crudos de un recibo, tal como los devuelve el servicio de OCR. <see cref="Texto"/> es todo el
/// texto leído (para detectar la forma de pago); nunca se escribe en los logs.
/// </summary>
public sealed record ReciboLeido(decimal? Total, double? ConfianzaTotal, DateOnly? Fecha, string? Comercio, string? Texto = null);

/// <summary>Lectura de tickets con Azure AI Document Intelligence (prebuilt-receipt).</summary>
public interface ILectorTickets
{
    /// <summary>
    /// Null si el servicio no está disponible: sin configurar, cuota agotada, error de Azure o más de 20 s.
    /// </summary>
    Task<ReciboLeido?> LeerAsync(Stream archivo, CancellationToken cancellationToken = default);
}

/// <summary>Busca entre los proveedores del usuario el que corresponde a un nombre leído de un ticket.</summary>
public interface IProveedorCoincidencia
{
    /// <summary>Id del proveedor si hay una coincidencia clara; null en cualquier otro caso.</summary>
    Task<Guid?> BuscarAsync(Guid usuarioId, string nombre, CancellationToken cancellationToken = default);
}

/// <summary>Sugiere concepto, categoría, forma de pago y cuenta para un ticket leído.</summary>
public interface ITicketSugerencias
{
    /// <summary>
    /// Forma de pago: la que diga el texto del ticket, si no la habitual con el proveedor.
    /// Concepto y cuenta: los habituales del usuario con ese proveedor (y esa forma de pago).
    /// Lo que no se pueda deducir con claridad queda a null.
    /// </summary>
    Task<TicketLeido> CompletarAsync(Guid usuarioId, TicketLeido ticket, string? texto, CancellationToken cancellationToken = default);
}
