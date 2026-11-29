using Kash.Shared.Application.Dtos;

namespace Kash.Application.Interfaces;

/// <summary>
/// Lectura de los presupuestos mensuales del usuario, con el nombre de su categoría.
/// </summary>
public interface IPresupuestoCategoriaRepository
{
    Task<IReadOnlyList<PresupuestoCategoriaListadoDto>> GetByUsuarioAsync(Guid usuarioId, CancellationToken cancellationToken = default);
}
