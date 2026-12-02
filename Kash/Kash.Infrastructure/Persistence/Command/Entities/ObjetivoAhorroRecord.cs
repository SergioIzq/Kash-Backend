namespace Kash.Infrastructure.Persistence.Command.Entities;

public sealed class ObjetivoAhorroRecord
{
    public Guid Id { get; set; }
    public Guid UsuarioId { get; set; }
    public string Nombre { get; set; } = null!;
    public decimal ImporteObjetivo { get; set; }
    public decimal ImporteAhorrado { get; set; }
    public DateTime? FechaLimite { get; set; }
    public DateTime FechaCreacion { get; set; }
    /// <summary>Cuenta de ahorro ligada: el progreso es su saldo (y no se aporta a mano).</summary>
    public Guid? CuentaId { get; set; }
}
