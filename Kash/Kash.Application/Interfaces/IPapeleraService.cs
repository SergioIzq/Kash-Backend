using Kash.Application.Features.Papelera;
using Kash.Domain;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Interfaces;

/// <summary>
/// Acceso a los movimientos con borrado lógico (Gasto, Ingreso, Traspaso), saltándose el filtro global.
/// </summary>
public interface IPapeleraService
{
    /// <summary>Kash:Papelera:VentanaRestauracion (30 días por defecto).</summary>
    TimeSpan VentanaRestauracion { get; }

    /// <summary>
    /// Movimiento eliminado del usuario, con tracking. Null si no existe, es de otro usuario o no está eliminado.
    /// </summary>
    Task<IMovimientoEliminable?> GetEliminadoAsync(TipoMovimiento tipo, Guid id, Guid usuarioId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Borra físicamente los movimientos eliminados antes de la ventana, con sus datos extra y tickets.
    /// Devuelve cuántos movimientos se purgaron. Lo ejecuta un job diario de Hangfire.
    /// </summary>
    Task<int> PurgarAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Borra físicamente todos los movimientos de la papelera que usan la cuenta (en los traspasos, como origen o
    /// destino), sin esperar a la ventana. Quien llama ya ha comprobado que la cuenta es del usuario.
    /// </summary>
    Task<int> PurgarCuentaAsync(CuentaId cuentaId, CancellationToken cancellationToken = default);
}
