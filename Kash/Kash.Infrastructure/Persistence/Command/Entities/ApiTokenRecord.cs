using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Infrastructure.Persistence.Command.Entities;

/// <summary>Token de API personal activo. Solo se guarda su hash; revocarlo borra la fila.</summary>
public sealed class ApiTokenRecord
{
    public Guid Id { get; set; }
    public UsuarioId UsuarioId { get; set; }
    public string Nombre { get; set; } = null!;
    public string Permiso { get; set; } = null!;
    public string Hash { get; set; } = null!;
    public DateTime FechaCreacion { get; set; }
}
